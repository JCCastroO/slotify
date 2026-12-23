# 0012. Identity: registration runs as a unit of work inside EF Core's execution strategy

- Status: Accepted. The reproduction test of #120 confirmed the risk (section 6), with a different symptom than first assumed.
- Date: 2026-12-23
- Related: issue #120 (needs-design)
- Builds on: ADR 0001, 0006 and 0011
- Amends: ADR 0006 section 3 (adds a second port next to `IIdentityUnitOfWork`, section 2 below)

## Context

- Identity runs with EF Core retries on: `IdentityModule` calls `EnrichNpgsqlDbContext<IdentityDbContext>()`
  without `DisableRetry`, so Aspire configures the Npgsql retrying strategy. `UseIdentityNpgsql`
  does not configure retries itself.
- `RegisterUserHandler` validates, hashes the password, calls `User.Register` (which generates the id
  with `Guid.CreateVersion7()`), adds the user and calls `IIdentityUnitOfWork.SaveChangesAsync` once.
  `ux_users_email` (`23505`) is translated to `identity.conflict.email_taken` (ADR 0006 section 9).
- EF Core runs a plain `SaveChanges` through the strategy with no `verifySucceeded`. If the commit
  succeeds but its outcome is unknown, the strategy runs `SaveChanges` again. The entities are still
  `Added` with the same id, so the insert hits `PK_users` (not `ux_users_email`, which is what the 409
  mapping handles). That `23505` is not translated, so it escapes as an unhandled `DbUpdateException`:
  the client gets 500, not 409 `email_taken`, for an account that
  was created. ADR 0011 (Consequences) recorded this risk.
- ADR 0011 rejected a shared cross-module unit of work: each module defines its own port.

## Decision

### 1. Same shape as ADR 0011, owned by Identity

Registration runs as one delegate (add the user, save) executed by the strategy, with an explicit
`verifySucceeded` that checks the created user id. The port, its contract and the rules for code
inside the delegate are those of ADR 0011 sections 2 to 4, restated here only where Identity differs.

### 2. Port (Identity.Application, no EF Core types)

```csharp
public interface IIdentityTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}
```

- New file next to `IIdentityUnitOfWork`. `IIdentityUnitOfWork.SaveChangesAsync` stays: it is what
  the delegate calls, and it keeps the constraint translation of ADR 0006 section 9.
- `verifySucceeded` is required and may be `null`, as in ADR 0011. It receives the `T` of the
  attempt whose commit failed, so the response carries that attempt's user id.
- **Fit with ADR 0006 section 3:** the repository still never saves, the handler still decides when
  to save, once per command; the save now happens inside a delegate that the port may run again.
  The conventions remain Identity's own; nothing is shared with Catalog.

### 3. Implementation (Identity.Infrastructure)

- `IdentityDbContext` implements the port, with the exact per-attempt contract of ADR 0011 section 3:
  `ChangeTracker.Clear()`, begin transaction, run `work`, roll back and return on a failed `Result`,
  otherwise mark "commit pending", commit, clear the mark. The strategy's callback runs the caller's
  `verifySucceeded` only when the commit was pending. State class and callback are `private`.
- Registered in `IdentityModule` as `IIdentityTransactions` resolved from the scoped `IdentityDbContext`,
  like `IIdentityUnitOfWork`.

### 4. Registration

- Outside the delegate, once: field validation, password hashing, metrics and outcome logs.
  Validation needs no database, so an invalid request opens no transaction. Hashing (PBKDF2,
  210,000 iterations) is CPU-heavy and its output does not depend on the attempt.
- Inside the delegate: `User.Register(email, hash)`, `users.Add`, `unitOfWork.SaveChangesAsync`,
  return `RegisteredUser`. A new aggregate is created per attempt (ADR 0011 section 4).
- `verifySucceeded: (registered, ct) => users.GetByIdAsync(registered.Id, ct) is not null`.
- **Duplicate email:** `23505` on `ux_users_email` is already turned into `Result.Error(EmailTaken)`
  inside `SaveChangesAsync`. It is a value, not an exception, so the port rolls back and returns it,
  and the strategy never retries it: 409 `email_taken`, `work` runs exactly once.
- Metrics (`Registration(Success | Duplicate | Invalid)`) are recorded once, from the final `Result`,
  after `ExecuteAsync` returns. `Duplicate` is detected by `ReferenceEquals(..., IdentityErrors.EmailTaken)`.

### 5. Other Identity writes

`AddOwnRole` keeps its single `SaveChangesAsync`. A commit-unknown re-run hits `pk_user_roles`, which
the handler already treats as success (ADR 0006 section 9). Accepted: the metric then reports
`already_held` instead of `granted`, as for Catalog reactivation (ADR 0011 section 5).

### 6. Reproduction first

The first test, before any production change, is a Testcontainers test that registers through the
production DI (so the strategy Aspire configures is the one used) with a test-only
`DbTransactionInterceptor` that throws a transient `PostgresException` (`40001`) after the first commit.
Observed before the change: 500 (`DbUpdateException`, `23505` on `PK_users`) and one row. After the change: 201,
the same id the row has, one row.

## Alternatives considered

- **Keep the single `SaveChanges` and map `email_taken` to success when the stored user "looks like"
  the request (compare password hash).** Needs a hash verification per conflict and still cannot
  tell a real duplicate from a retried one. Rejected.
- **Generate the id before the delegate and pass it to the domain.** Not needed: `verifySucceeded`
  receives the failed attempt's `T` (ADR 0011, same alternative). Rejected.
- **Disable retries for Identity.** Turns every transient failure into a 500. Rejected.
- **Shared cross-module unit-of-work project.** Rejected in ADR 0011; out of scope of #120.
- **Change Identity's retry budget to Catalog's (3 retries, 1 s) in `UseIdentityNpgsql`.** Would make
  `UserPersistenceTests`-style contexts use the production strategy, but #120 excludes retry
  configuration changes. Left for a separate decision.

## Consequences

- A commit-unknown registration returns 201 with the created user's id instead of a false 409.
- Each registration opens an explicit transaction; EF Core uses a savepoint inside it. Negligible cost.
- Future Identity handlers with more than one statement in one transaction, or whose re-run is not
  idempotent, use `IIdentityTransactions` and state their commit-unknown strategy.
- Architecture and QA checks:
  - `Slotify.Identity.Application` does not reference `Microsoft.EntityFrameworkCore*` or `Npgsql*`;
    no Identity project references Catalog's port. Architecture tests pass.
  - By search: `BeginTransaction` appears in Identity only inside `IdentityDbContext.ExecuteAsync`;
    every `ExecuteAsync` call passes `verifySucceeded` explicitly; no `metrics.` call and no
    `passwordHasher.` call is inside a `work` delegate.
