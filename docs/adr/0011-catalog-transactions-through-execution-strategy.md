# 0011. Catalog: lock transactions run as a unit of work inside EF Core's execution strategy

- Status: Accepted (direction (b) approved by the human on 2026-12-23; refinements below)
- Date: 2026-12-23
- Related: issue #95 (needs-design); delivered in two tasks, A and B (section 6)
- Builds on: ADR 0001, 0003, 0008, 0009 and 0010
- Amends:
  - ADR 0006, alternatives, "advisory lock inside a transaction (run through EF Core's execution
    strategy, because retries are enabled)": this ADR defines how that is done, for Catalog
    (section 2). Any module that needs an explicit transaction follows the same shape.
  - ADR 0009 section 5, "Limits under concurrency": the add handlers keep the lock, count, insert
    order, but run it as a delegate passed to `ICatalogTransactions.ExecuteAsync` (section 2), not
    through a transaction object they open and commit.
  - ADR 0010 section 3: the same applies to reactivation.

## Context

- `CatalogModule` calls `EnrichNpgsqlDbContext<CatalogDbContext>(settings => settings.DisableRetry = true)`.
  The reason is that four handlers (`AddService`, `AddProfessional`, `ReactivateService`,
  `ReactivateProfessional`) open a user-initiated transaction with `ICatalogTransactions.BeginAsync`
  to take the business row lock (`SELECT ... FOR UPDATE`) before they count and write.
  `NpgsqlRetryingExecutionStrategy` throws on user-initiated transactions that are not wrapped in
  the strategy, so retry had to be turned off for the whole module.
- ADR 0006 already states that lock transactions must run through the execution strategy. No code
  does that.
- With retry off, a transient failure (dropped connection, failover, `40001` or `40P01`) becomes a
  500 for every Catalog write, including the single-`SaveChanges` handlers that would retry safely.
- `ICatalogTransaction` exposes only `CommitAsync` and `DisposeAsync`. Its shape cannot be run
  again, because the strategy needs to run the whole unit of work again, not only the commit.
- The domain generates ids inside `Service.Create` and `Professional.Register`
  (`Guid.CreateVersion7()`, ADR 0009 section 1). The handlers check "business not found" before
  "invalid fields". Both are kept.
- When a reactivation finds the item already active, the handler returns `Result.Success()` with
  outcome `unchanged` and does not check the limit (ADR 0010 section 3). The domain's
  `Reactivate()` is idempotent and returns `bool`.

## Decision

### 1. Option (b): the whole unit of work is a delegate run by the strategy

Option (b) from #95 is confirmed. The lock, the checks, the writes and the commit form one
delegate. The Infrastructure runs it inside `Database.CreateExecutionStrategy().ExecuteAsync`.
After that change, retries can be turned on safely (task B).

### 2. Port (Catalog.Application, no EF Core types)

```csharp
public interface ICatalogTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}
```

- `ICatalogTransaction` and `BeginAsync` are removed.
- `verifySucceeded` is a required parameter that may be `null`. Each call site must state its
  commit-unknown strategy, either with a check or with `verifySucceeded: null` (meaning "re-running
  is idempotent"). There is no overload that leaves it out, so the choice is never silent.
- `verifySucceeded` receives the `T` returned by **the attempt whose commit failed**. That is why
  no id has to be generated before the delegate (see Alternatives).
- Non-generic `Result` handlers use a small `T` that carries the outcome (for example `bool changed`
  or an outcome enum) and turn it into `Result` after the call.

### 3. Implementation contract (CatalogDbContext, Infrastructure)

The implementation has the same semantics as EF Core's `ExecuteInTransactionAsync`, with one
difference: a business failure must **roll back**, not commit. `ExecuteInTransactionAsync` always
commits when the operation returns, so it is not used directly. Instead,
`strategy.ExecuteAsync(state, operation, verifySucceeded, ct)` is called with a private per-call
state object. Each attempt does this:

1. `ChangeTracker.Clear()`. Nothing tracked by an earlier attempt, or before the call, survives.
2. `Database.BeginTransactionAsync`.
3. `var result = await work(ct)`.
4. If `!result.IsSuccess`: roll back, `ChangeTracker.Clear()`, return `result`. **Business
   outcomes are values, not exceptions, so the strategy never retries them.** This includes the
   `23505` and the unassign translations of `ICatalogUnitOfWork.SaveChangesAsync`, which already
   return `Result.Error`.
5. Store `result` in the state and set `CommitFailed = true`. Commit. Set `CommitFailed = false`.
   Return `result`.

The strategy's `verifySucceeded` callback returns "not succeeded" when `CommitFailed` is false or
the caller passed `null`. Otherwise it calls `ChangeTracker.Clear()`, runs the caller's
`verifySucceeded(state.Result.Value, ct)`, and, when that returns true, returns the stored `result`
as the final outcome.

- Exceptions thrown by `work` or by the database go through the strategy's `ShouldRetryOn`. Only
  transient `NpgsqlException`s are retried, and the transaction is disposed (rolled back) before
  the next attempt.
- `OperationCanceledException` is not retried.
- `CatalogDbContext` stays the single implementer (as now). The state class and the callback are
  `private`. No EF Core, `ExecutionResult` or `IDbContextTransaction` type crosses the port.

### 4. Rules for code inside `work`

- It must be safe to re-run from scratch: load everything again through the repositories, and do
  not reuse entities or aggregates created in an earlier attempt or before the call.
- **Metrics are recorded outside the delegate**, once, from the final `Result<T>`. Errors are
  mapped to outcomes by error identity (`ReferenceEquals` on `CatalogErrors.*`, as today). Outcome
  logs are also written outside the delegate, so they are not repeated per attempt.
- No `BeginTransactionAsync`, `SaveChanges` outside `ICatalogUnitOfWork`, or nested `ExecuteAsync`.
- `ServiceNameConflict.EnrichAsync` stays outside the delegate (it is a read after the outcome).

### 5. Commit-unknown strategy per handler

| Handler | `T` | `verifySucceeded` | Why |
|---------|-----|-------------------|-----|
| `AddService` | `AddedService` | `(added, ct) => services.GetByIdAsync(added.Id, ct) is not null` | Re-running after a commit that did succeed would hit `ux_services_business_name` and return 409 for a service that was created |
| `AddProfessional` | `AddedProfessional` | `(added, ct) => professionals.GetByIdAsync(added.Id, ct) is not null` | Names are not unique, so re-running would silently create a second professional and use up a place in the limit |
| `ReactivateService` | outcome (`Success` or `Unchanged`) | `null` | Re-running is idempotent. If the commit succeeded, the re-run sees `IsActive` and returns success with `unchanged` (204, no limit check, per ADR 0010 section 3). If it failed, the re-run checks the limit again under the lock, which is correct |
| `ReactivateProfessional` | same | `null` | same |

- Known and accepted consequence: when a reactivation's commit outcome is unknown but the commit
  did succeed, the metric reports `unchanged` instead of `success`. The HTTP response is the same.
  Using `verifySucceeded` that checks `IsActive` would fix the metric, but it adds a query path and
  can report success for a reactivation done by someone else. Rejected for simplicity.
- `verifySucceeded` queries run on the same context, outside any transaction, after the tracker
  has been cleared.

### 6. Delivery

**Task A: port and migration, no behavior change.** `DisableRetry` stays `true`.

- Replace the port (section 2). Implement it in `CatalogDbContext` (section 3). Delete
  `ICatalogTransaction`, `BeginAsync` and the nested `CatalogTransaction`.
- Migrate the four handlers (sections 4 and 5). Keep the order of checks inside `work` exactly as
  it is: lock, not found, validate/load, already active, limit, write, save.
- With `DisableRetry = true`, `CreateExecutionStrategy()` returns the non-retrying strategy, which
  runs the delegate once. The behavior is the same as today. The existing concurrency tests must
  pass unchanged (only their construction may change).
- Replace the four `FakeTransactions` in the handler tests with one shared fake. By default it runs
  `work` once, records `begin`, `commit` or `rollback`, and can be told to run `work` twice
  (simulating a retry) or to call `verifySucceeded` (simulating commit-unknown). Unit tests use it
  to prove re-running is safe and that metrics are recorded once.
- Remove `NoTransactions` from the Edit tests if the handlers no longer take the port (they do not
  today; it is only DI wiring).

**Task B: turn retries on, with regression tests.**

- Retry is configured **in one place that tests also use**. Recommendation: put
  `npgsql.EnableRetryOnFailure(maxRetryCount, maxRetryDelay, errorCodesToAdd: null)` in
  `UseCatalogNpgsql`, and remove the Aspire override, or keep Aspire `DisableRetry = true` so Aspire
  does not configure a second strategy. The task must check which of these Aspire 17.0.2 accepts
  without the "conflicting retry configuration" error, and write the result in this ADR. If retry
  is left to Aspire alone, the Testcontainers tests that build `CatalogDbContext` with
  `UseCatalogNpgsql` would not run the production strategy, and the regression tests would prove
  nothing.
- Retry budget: an **estimate, not measured**. Use 3 retries with at most 1 second between them,
  so a request is not held for EF's default (6 retries, up to 30 seconds). The row lock is not held
  during the wait, because each attempt's transaction is rolled back first.
- Move `RegisterBusiness` to `ExecuteAsync` with a `verifySucceeded` that checks the id. With
  retries on, a commit-unknown retry of its single `SaveChanges` would hit
  `ux_businesses_owner_name` and return 409 for a business that was created. The other
  single-`SaveChanges` handlers are already safe to re-run: assign (`23505` on the PK becomes
  success), unassign (0 rows becomes success), edit and deactivate (idempotent updates of changed
  columns).
- Testcontainers regression tests use a test-only `DbCommandInterceptor` /
  `DbTransactionInterceptor` that injects a transient `PostgresException` (SqlState `40001`). The
  task must check that Npgsql marks it as `IsTransient`.
  1. Failure on the first `SELECT ... FOR UPDATE` of the first attempt: the operation succeeds and
     exactly one row is written, for each of the four handlers.
  2. Commit-unknown: the commit runs, then the interceptor throws. Add handlers return 201 with the
     **same id**, and exactly one row exists. Reactivate handlers return success, and the row is
     active.
  3. Business errors (`limit_reached`, `service_name_taken`, `not_found`, `invalid`) run `work`
     exactly once (counted by the interceptor or by a counter in the test).
  4. All existing concurrency tests pass with retries on, including "exactly one success at limit
     minus one".

## Alternatives considered

- **(a) Keep `DisableRetry` and only document it.** No code change, but every Catalog write fails
  on any transient error, and ADR 0006's rule stays broken. Rejected.
- **Use `ExecuteInTransactionAsync` directly.** It commits whatever the operation returns, so a
  `Result.Error` after a failed `SaveChanges` would be committed (or would fail on an aborted
  transaction), and business errors would need exceptions to roll back. That breaks ADR 0001
  (Result inside). Rejected in favour of the same semantics over `ExecuteAsync` (section 3).
- **Generate the id before the delegate** (as first proposed). It works, but the domain factories
  would need an id parameter (ADR 0009 section 1), or `Create` would have to run before the
  not-found check, which reorders 404 and 400. Passing the failed attempt's `T` to
  `verifySucceeded` gives the same guarantee with no domain change. Rejected.
- **`verifySucceeded` checking `IsActive` for reactivation.** Covered in section 5. Rejected.
- **Throwing for business outcomes and catching them outside the strategy.** Exceptions as control
  flow, and the strategy would have to be taught not to retry them. Rejected.
- **A generic `IUnitOfWork.ExecuteAsync` shared by all modules.** It would need a shared kernel
  project and would couple module persistence. Each module defines its own port (ADR 0006 section
  3 does the same for Identity). Rejected.
- **Serializable isolation instead of the row lock.** It would need retries on `40001` as a normal
  path and would change ADR 0009's locking design. Out of scope.

## Consequences

- Catalog writes survive transient database failures once task B ships. Until then (after task A),
  the behavior is the same as today.
- Every future Catalog handler that needs a lock or more than one statement in one transaction must
  use `ExecuteAsync` and state its commit-unknown strategy. Handlers that call `SaveChangesAsync`
  once need nothing.
- A commit-unknown reactivation is counted as `unchanged` (section 5).
- Retries add latency under failure, up to the budget in task B. The row lock is not held while
  waiting.
- **Risk outside Catalog:** Identity already runs with retry on (Aspire default) and saves a new
  user with a single `SaveChanges`. A commit-unknown retry there would return 409 `email_taken` for
  an account that was created. Not fixed here. A follow-up issue for Identity is recommended, using
  the same port shape.
- Architecture and QA checks:
  - The existing rule still holds: `Slotify.Catalog.Application` does not reference
    `Microsoft.EntityFrameworkCore*` or `Npgsql*`. The architecture tests must pass.
  - QA checks by search that `BeginTransaction` appears only inside
    `CatalogDbContext.ExecuteAsync`, that `ICatalogTransaction` no longer exists, that every
    `ExecuteAsync` call passes `verifySucceeded` explicitly, and that no `metrics.` call is made
    inside a `work` delegate.

## Task B: verification results (2026-12-23)

- **Retry configuration.** `UseCatalogNpgsql` calls
  `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 1s, errorCodesToAdd: null)`. The production
  module and every Testcontainers test build `CatalogDbContext` through it. `CatalogRetryConfigurationTests`
  asserts that the context built by `UseCatalogNpgsql` and the one resolved from the production DI
  registration both get `NpgsqlRetryingExecutionStrategy` with `MaxRetryCount = 3` and
  `MaxRetryDelay = 1s`.
- **Aspire 17.0.2 (`Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`), checked by running the assertion
  above against both setups:**
  - `DisableRetry = true` kept in `CatalogModule`: no error, one strategy, budget 3 and 1 s.
  - `DisableRetry` override removed: also no "conflicting retry configuration" error, one strategy,
    budget 3 and 1 s (Aspire did not replace the module's strategy).
  - **Chosen: keep `DisableRetry = true`.** Both work in 17.0.2, but this way the module is the only
    owner of the strategy and the result does not depend on how Aspire orders its own configuration,
    which a later Aspire version could change. The test above fails if that ever drifts.
- **Transient `40001`.** `PostgresException.IsTransient` is `true` for SqlState `40001`
  (`serialization_failure`) in the Npgsql version in use (10.0.4), and
  `NpgsqlRetryingExecutionStrategy.ShouldRetryOn` retries it. Both are asserted in
  `CatalogRetryConfigurationTests.Npgsql_treats_a_serialization_failure_40001_as_transient_and_the_strategy_retries_it`.
- **Regression tests.** `CatalogRetryRegressionTests` injects `40001` with a test-only
  `DbCommandInterceptor` (first `SELECT ... FOR UPDATE`) and `DbTransactionInterceptor` (after commit).
  With the retry line removed from `UseCatalogNpgsql`, 12 of those and the configuration tests fail.
- **`RegisterBusiness`** now runs through `ExecuteAsync`, with `verifySucceeded` checking the business id.
  Validation runs inside the delegate (a new aggregate per attempt), so an invalid request now opens
  and rolls back an empty transaction before returning the same 400.
