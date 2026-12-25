# 0016. Booking: the Reservation aggregate, double-booking protection and idempotency

- Status: Proposed (draft, needs human approval in PR review)
- Date: 2026-12-24
- Related: issue #142 (needs-design); spec `docs/specs/001-project.md` steps 6, 7 and 8 (step 9 only for the
  state vocabulary). Feeds #148, #149, #160, #162 and #167; #174 (Pix) and #175 (pending and expiry) build on it
- Builds on: ADR 0001 (error codes), 0003 (schema per module), 0004 (error mapping), 0006 (ownership),
  0009 (service copy rule), 0011 and 0012 (transactions port), 0014 (`btree_gist`, constraint names),
  0015 (slot calculation, contracts, routes, `Slotify.Booking` meter)
- **Refines ADR 0015** (it left these open, see its "Not decided here" line): the Booking error code
  style and the code of the unknown-zone failure (ADR 0015 section 5 and section 7), and the code of a
  missing business (ADR 0015 section 7 and its open question 6). ADR 0015 is not edited by this ADR; until
  open question 10 below is answered, #151, #152 and the other dependent tasks follow the codes of this ADR
- Number: **0016 is provisional.** It is the next free number at the time of writing; numbers are assigned at
  merge time, so the file may be renamed if another ADR lands first
- Human approval: **Approved by: [pending human review]. Date: [pending]**. The decisions below marked
  **[confirmed]** were taken by the human on 2026-12-23 (aggregate name `Reservation`, four statuses defined
  now and only `confirmed` created in step 6, ADR 0004 mapping with 422 including `booking_already_started`,
  visible-ASCII `Idempotency-Key`, D5). Items marked **[choice]** were picked by the author and need an
  explicit answer; the rest follows the spec

## Decisions taken

All rows are proposals until the approval line above is filled.

| # | Question | Decision |
|---|----------|----------|
| Q1 | Aggregate name **[confirmed]** | **`Reservation`**, in `Slotify.Booking.Domain`. A class named `Booking` cannot live in a namespace under `Slotify.Booking`: inside `Slotify.Booking.*`, the simple name `Booking` binds to the namespace and the compiler reports CS0118 (`'Booking' is a namespace but is used like a type`). Aliases, `global::` prefixes or renaming the namespace are rejected (section 1). The table stays `booking.bookings`, the routes keep `bookings`, the user-facing word stays "booking", and so do error codes (`booking.*`) and the metric prefix. Only the C# types say `Reservation` |
| Q2 | Status vocabulary **[confirmed]** | Four values, all defined now: `pending`, `confirmed`, `cancelled`, `expired` (section 2). Step 6 creates only `confirmed`; `pending` and `expired` are created by #175. Defining them now means #175 adds no migration for the check constraint |
| Q3 | Columns | Section 3. Includes `currency` (ADR 0009 copy rule), `cancelled_at`, `cancelled_by`, and `version` (integer, also the EF concurrency token). `expires_at` is added by #175, not now |
| Q4 | Transactions port | `IBookingTransactions` and `IBookingUnitOfWork`, exactly the shape of ADR 0011 section 2 and ADR 0012 (section 5). Retry budget **3 retries, at most 1 s apart**, configured in `UseBookingNpgsql` (section 6) |
| Q5 | Error categories **[confirmed]** | ADR 0004 table, no new category. 400 malformed input; **422** for `slot_not_offered`, `service_not_offered`, `change_window_closed` and `booking_already_started`; **409** for conflicts with current state: `slot_taken`, `item_inactive`, `booking_not_active`, `idempotency_key_reused`; 404 for anything not found or not visible. The spec's own table (400 and 409 for those four) is overridden by ADR 0004, as the spec itself allows (section 4) |
| Q6 | Constraint names | `ex_bookings_no_overlap` (not the spec's `bookings_no_overlap`), plus `pk_`, `ck_`, `ix_` names in section 3. Prefixes follow ADR 0014 Q11 |
| Q7 | `btree_gist` | Reused as in ADR 0014 Q12: `HasPostgresExtension("btree_gist")` in `BookingDbContext`, installed in `public`, idempotent `CREATE EXTENSION IF NOT EXISTS`, no `Down` drops it |
| Q8 | Constraint to error | `23P01` on `ex_bookings_no_overlap` is translated, by constraint name, to `Result.Error` `booking.conflict.slot_taken` inside `IBookingUnitOfWork.SaveChangesAsync`. It is a value, so the execution strategy never retries it. An unmapped `23P01` still propagates (section 5) |
| Q9 | Idempotency hash | SHA-256 over a versioned canonical string of `businessId`, `serviceId`, `professionalId` and the `startsAt` **instant in UTC** (section 7). Not the raw body, not the key, not the client id |
| Q10 | Idempotency key format **[confirmed]** | `Idempotency-Key`: visible ASCII only (0x21 to 0x7E), 1 to 100 characters, case-sensitive, no trimming. Anything else, a missing header, or more than one header value is 400 `booking.validation.idempotency_key_required` |
| Q11 | Response storage | The JSON of the original 201 body, in `response_body jsonb`, written in the same transaction. A replay returns equivalent JSON (same values; `jsonb` may reorder keys and drop whitespace) with 201 and a `Location` rebuilt from the stored id, whatever happened to the booking since (section 7) |
| Q12 | Key retention | Keys older than 24 h are deleted by a small hosted service every 15 minutes, `created_at` via `TimeProvider` (section 7). **[choice]** the 15 minutes |
| Q13 | Lock target and mode | Cancel and reschedule lock the **booking row** with `SELECT ... FOR NO KEY UPDATE`, the mode of ADR 0014 Q3. No advisory lock for cancel and reschedule. Create takes a transaction advisory lock on the professional after the fast-path check and before the insert (amended 2026-12-25, task #166, see the amendment at the end) and is also guarded by the idempotency key row and the exclusion constraint (section 8) |
| Q14 | Lock order | Create locks in this order: the idempotency key row, then the advisory lock on the professional, then the booking insert. Cancel and reschedule take only the booking row lock. Nothing takes the advisory lock after another lock, so no cycle is possible (amended 2026-12-25, task #166). The ownership read and the Catalog read happen before the transaction, never inside it (section 8) |
| Q15 | Commit-unknown strategy | Create, cancel and reschedule all use `verifySucceeded: null`, each for a stated reason (section 9). No handler needs a verification query |
| Q16 | Check-then-act gap **[choice]** | Accepted: the Catalog read runs **outside** the transaction delegate (once, before the first attempt). The owner can change the schedule between that read and the commit; the booking then exists for a time that is no longer offered. The spec already says schedule changes never cancel bookings (section 10) |
| Q17 | D5 **[confirmed]** | The owner may cancel or reschedule until the booking starts. The client may do it until 2 hours before the start, with exactly 2 hours still allowed (section 9) |
| Q18 | Who is the actor | Decided by relation, not by claim: the booking's `client_id`, or the owner of the booking's business (`IBusinessOwnership`). A user who is both gets the owner rules **[choice]**. Anyone else gets 404 (section 8) |
| Q19 | Routes | Under `/v1/booking/`, as the slots route of ADR 0015 Q13 (section 11) |
| Q20 | Wire instants in booking responses **[choice]** | UTC (`Z`), because reads make no Catalog call and so have no zone. The slots endpoint (ADR 0015) keeps the business-zone offset. Clients get the zone from the business summary (ADR 0015 Q12) |
| Q21 | Error code of an unknown zone | ADR 0015 chose `booking.slots.unknown_time_zone`. `slots` is not one of the five categories of ADR 0001, so the mapper would turn it into a 500 with the fallback code. Changed to **`booking.business.unknown_time_zone`** (422, as ADR 0015 intended). The metric outcome stays `unknown_time_zone` |
| Q22 | Metrics | Section 12, all on the `Slotify.Booking` meter |

## Context

- Spec step 6 creates bookings, step 7 makes double booking impossible and adds the idempotency key, and step 8
  adds cancel and reschedule. They share one table, one constraint and one transaction shape, so one ADR covers
  them. Step 9 only matters here because the status vocabulary must already contain its values.
- `Slotify.Booking.Domain` already has `BookingErrors` and `BookingException`. Neither is a type called
  `Booking`, so they are not affected by the clash of Q1.
- ADR 0015 fixed the calculator (`SlotCalculator`), the Catalog contracts (`IBusinessOwnership`,
  `ISchedulingReadContract`) and the rule that step 6 reuses the calculator, so what is offered and what is
  accepted cannot disagree.
- ADR 0011 and 0012 gave Catalog and Identity a port that runs the whole unit of work inside EF Core's
  execution strategy, with an explicit commit-unknown choice. Booking has no writes yet, so it can start
  with retries on (its `BookingModule` calls `EnrichNpgsqlDbContext<BookingDbContext>()` with no override
  today, which will be changed, section 6).
- ADR 0014 gave the repo its exclusion-constraint conventions: raw SQL in the migration (EF cannot model it),
  `ex_` prefix, `btree_gist` in `public`, a Testcontainers test asserting `pg_constraint.contype = 'x'`.
- The spec says to write the race test first and watch it fail (step 6 "known gap"). That ordering is for the
  tasks that implement this ADR, and is listed in section 13.

## Decision

### 1. The aggregate name (Q1)

- The aggregate root is `Slotify.Booking.Domain.Reservation`; its status type is `ReservationStatus`, its
  repository `IReservationRepository` (one repository per aggregate, ADR config), its EF entity
  configuration `ReservationConfiguration`, and its domain errors stay in the existing `BookingErrors`.
- Why not `Booking`: inside any `Slotify.Booking.*` namespace the compiler resolves `Booking` to the
  namespace `Slotify.Booking` before it considers a type of that name in the current namespace, so
  `Booking.Create(...)` fails with CS0118. Every file would need `global::Slotify.Booking.Domain.Booking`
  or a `using Booking = ...` alias.
- Rejected ways out: an alias in every file (noise, easy to forget, and it hides the problem); renaming the
  namespace or the module (the module name is fixed by the config and the spec); a different name per layer.
- The rename does **not** leak: the table is `booking.bookings`, URLs say `bookings`, error codes are
  `booking.*`, metrics are `slotify.booking.*`, and docs and the spec keep saying "booking". A reader meets
  `Reservation` only in C#. This sentence is the ADR's record of the naming, as the human asked.
- Identity of the aggregate: `Guid` (no strongly typed ids, like the rest of the repo), generated by
  `Reservation.Create` with `Guid.CreateVersion7()` (ADR 0009 section 1, ADR 0011 section 2).
- No foreign keys to `catalog` or `identity` (spec step 6, ADR 0003). `business_id`, `professional_id`,
  `service_id` and `client_id` are plain `uuid` values owned by other modules.

### 2. States (Q2)

`ReservationStatus` is stored as lower-case `text` (`pending`, `confirmed`, `cancelled`, `expired`), through
an explicit EF value converter, never by enum ordinal. `ck_bookings_status` checks the four values.

| From | Event | To | Created or used by |
|------|-------|----|--------------------|
| (new) | step 6 | `confirmed` | this ADR (the only status created by step 6) |
| (new) | the service has a price (step 9) | `pending` | #175 |
| `pending` | deposit paid | `confirmed` | #175, #174 |
| `pending` | 15 minutes pass | `expired` | #175 |
| `pending` | cancelled | `cancelled` | #175 |
| `confirmed` | cancelled (step 8) | `cancelled` | this ADR |

- `cancelled` and `expired` are final. Only `confirmed` can be rescheduled.
- **Active** means `pending` or `confirmed`; those are the statuses that hold a slot (the `WHERE` of
  the exclusion constraint, section 5) and that the busy-period query of ADR 0015 uses (with the expiry
  rule of #175 on top).
- The domain exposes the transitions as methods that return `Result` (`Cancel`, `Reschedule`) and keep the
  aggregate unchanged on failure. #175 adds the `pending` transitions; it must not change this table.
- Step 6 does not create `pending`, but `Cancel` and the "active" definition already treat it correctly.
  Cancelling a `pending` booking has no 2-hour rule (spec step 9); that rule belongs to #175, so until then
  the `pending` branch of `Cancel` is unreachable until #175 creates `pending` rows, and #175 owns its
  behavior and tests.

### 3. Persistence (Q3, Q6, Q7)

Schema `booking`. Migration added by the first task that creates the table, with the model snapshot merged in
sequence like Catalog's (ADR 0009).

**`booking.bookings`**

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | `pk_bookings` |
| `business_id` | `uuid not null` | |
| `professional_id` | `uuid not null` | |
| `service_id` | `uuid not null` | |
| `client_id` | `uuid not null` | from the token, never from the body |
| `starts_at` | `timestamptz not null` | UTC instant |
| `ends_at` | `timestamptz not null` | `ck_bookings_range`: `starts_at < ends_at` |
| `service_name` | `varchar(100) not null` | copy; same limit as `catalog.services.name` (`ServiceName.MaxLength`) |
| `duration_minutes` | `integer not null` | copy; `ck_bookings_duration`: `> 0` |
| `price_in_cents` | `integer not null` | copy; `ck_bookings_price`: `>= 0` |
| `currency` | `char(3) not null` | copy; `ck_bookings_currency`: `currency = 'BRL'`, as `ck_services_currency` (ADR 0009) |
| `status` | `text not null` | `ck_bookings_status` (section 2) |
| `version` | `integer not null` | starts at 1; `ck_bookings_version`: `>= 1`; EF concurrency token (below) |
| `created_at` | `timestamptz not null` | `TimeProvider` |
| `cancelled_at` | `timestamptz null` | |
| `cancelled_by` | `uuid null` | user id of the actor (client or owner) |

- Copy rule (ADR 0009 Consequences): `service_name`, `duration_minutes`, `price_in_cents` and `currency` are
  copied from the Catalog `ServiceSnapshot` (ADR 0015 section 3) at creation and never change. A later change to the
  service does not alter the booking, and reschedule keeps them. The currency column exists although BRL is
  fixed (ADR 0009 rejected "no currency column"); the check makes a future multi-currency change a migration, not a
  silent reinterpretation.
- `ck_bookings_cancelled`: `(status = 'cancelled') = (cancelled_at IS NOT NULL)` and
  `(cancelled_at IS NULL) = (cancelled_by IS NULL)`. An `expired` row has neither.
- **`version`:** an integer owned by the domain. `Reservation.Create` sets 1; every method that changes the row
  (`Cancel`, `Reschedule`, and the #175 transitions) adds 1. A no-op (cancel of a cancelled booking,
  reschedule to the same target) does not. The property is configured with `IsConcurrencyToken()`, so EF adds
  `AND version = @old` to every UPDATE. It is **not** `xmin` and not `IsRowVersion`: the same number goes
  into the step 10 events ("when Booking sends it, the booking `version`"). Because every change takes the
  row lock first (section 8), the token is a safety net; an unexpected `DbUpdateConcurrencyException` is not
  translated and surfaces as 500, since it means a handler skipped the lock (a bug, not a business outcome).
- Indexes: `ix_bookings_client_starts` on `(client_id, starts_at)` (client list), `ix_bookings_business_starts`
  on `(business_id, starts_at)` (owner list). The busy-period query of ADR 0015 is served by the gist index
  behind the exclusion constraint (`professional_id` equality plus range overlap); a dedicated index is not
  added without a measured plan.
- `ex_bookings_no_overlap`, raw SQL in the migration (Q13 of ADR 0014):

```sql
ALTER TABLE booking.bookings
  ADD CONSTRAINT ex_bookings_no_overlap
  EXCLUDE USING gist (
    professional_id WITH =,
    tstzrange(starts_at, ends_at, '[)') WITH &&
  )
  WHERE (status IN ('pending', 'confirmed'));
```

  The spec calls it `bookings_no_overlap`. The repo's convention (ADR 0014 Q11) is the `ex_` prefix, and the
  table name comes next, so the name is `ex_bookings_no_overlap`. Half-open `[)` means a booking that ends at
  10:00 does not conflict with one that starts at 10:00 (spec "Intervals"). The `WHERE` keeps cancelled
  and expired rows out of the check, so a freed slot can be booked again.
- `btree_gist` (Q7): the model calls `HasPostgresExtension("btree_gist")`, which emits
  `CREATE EXTENSION IF NOT EXISTS btree_gist` and appears in the snapshot. It is installed in `public`
  (ADR 0014 Q12): Catalog's migration already creates it there, and the idempotent statement makes the two
  migrations independent of merge order. The `uuid` operator class is found because `public` is on every
  module's `search_path`. `Down` drops only the table.
- Drift guard (as ADR 0014 Q13): a Testcontainers test asserts `pg_constraint` has `ex_bookings_no_overlap`
  with `contype = 'x'`, and that a raw overlapping insert fails with `23P01`, and that the same insert with
  `status = 'cancelled'` succeeds.

**`booking.idempotency_keys`**

| Column | Type | Notes |
|--------|------|-------|
| `client_id` | `uuid not null` | |
| `idempotency_key` | `varchar(100) not null` | `ck_idempotency_keys_key`: matches `^[\x21-\x7E]{1,100}$` |
| `request_hash` | `bytea not null` | SHA-256, `ck_idempotency_keys_hash`: `octet_length = 32` |
| `response_body` | `jsonb null` | set in the same transaction as the insert; never read while null |
| `created_at` | `timestamptz not null` | |

- `pk_idempotency_keys` on `(client_id, idempotency_key)`; `ix_idempotency_keys_created_at` on `created_at`
  for the cleanup. The spec names the column `key`; `idempotency_key` avoids quoting in the raw SQL.
- `response_body` is nullable only because the row is written first, to serialize concurrent requests
  (section 7). The row and its response are committed or rolled back together, so a committed row always
  has a body.
- Case-sensitive: `Key-A` and `key-a` are different keys. The table uses PostgreSQL's default
  deterministic collation, whose equality is byte equality, so this holds without a special collation.

### 4. Error categories and the ADR 0004 resolution (Q5, Q21)

The spec's step 6 table uses 400 for `slot_not_offered` and `service_not_offered`, and step 8 uses 409 for
`change_window_closed` and `booking_already_started`. ADR 0004 (accepted) says: 400 is for the *shape* of the
input, 422 for "the request is well formed, the domain refuses it", 409 for a conflict with current state, and
the spec itself says "keep yours" where it disagrees with the ADRs. Resolution **[confirmed]**:

- A time that the calculator would not offer, a professional who does not do the service, an edit after the
  window closed and an edit after the start are all well-formed requests refused by a business rule: **422**,
  category `business`. This is also why `booking_already_started` is 422, not 409.
- `slot_taken`, `item_inactive`, `booking_not_active` and `idempotency_key_reused` depend on state that changes
  between requests (another client, the owner, an earlier request): **409**, category `conflict`.
- The spec's 400 for malformed input stays 400 (`validation`).

| Status | Code | When |
|--------|------|------|
| 400 | `booking.validation.idempotency_key_required` | header missing, repeated, empty, more than 100 characters, or any character outside 0x21 to 0x7E |
| 400 | `booking.validation.invalid_starts_at` | missing, not ISO 8601, or no offset |
| 400 | `booking.validation.invalid_request` | an empty id, a malformed `professionalId`, a malformed `bookingId` in the body |
| 400 | `booking.validation.invalid_range` | the owner list filter: `to` before `from`, or the range above the limit of #167 |
| 401 | | no token (and 403 for the wrong role, ADR 0006) |
| 404 | `booking.not_found.business` | unknown business (contract `BusinessNotFound`), or the owner list of a business the user does not own |
| 404 | `booking.not_found.service` | contract `ServiceNotFound` |
| 404 | `booking.not_found.professional` | contract `ProfessionalNotFound` |
| 404 | `booking.not_found.booking` | unknown id, **or** a booking the user may not see (spec: existence stays hidden) |
| 409 | `booking.conflict.item_inactive` | contract `ServiceInactive` or `ProfessionalInactive` (create and reschedule) |
| 409 | `booking.conflict.slot_taken` | an active booking overlaps: found by the fast-path check or by the constraint |
| 409 | `booking.conflict.booking_not_active` | cancel or reschedule of a booking that is `expired`, or reschedule of a `cancelled` one; (reschedule of `pending`, #175) |
| 409 | `booking.conflict.idempotency_key_reused` | the key exists for this client with a different request hash |
| 422 | `booking.business.slot_not_offered` | the time is outside working hours, off the grid, in the past, beyond the horizon, or on a day off |
| 422 | `booking.business.service_not_offered` | contract `ProfessionalDoesNotOfferService` |
| 422 | `booking.business.change_window_closed` | client acts less than 2 hours before the start |
| 422 | `booking.business.booking_already_started` | `now >= starts_at`, for any actor |
| 422 | `booking.business.unknown_time_zone` | the business zone is unknown to the TZDB (ADR 0015 section 5, code changed by Q21) |
| 500 | `unexpected` (ADR 0004) | everything else, including contract `InvalidRange` (the handler builds the range, so it is a bug) |

- Cancelling a `cancelled` booking is **204** (spec "safe to repeat"), not `booking_not_active`.
- Details never contain names or emails; `detail` is a fixed text per code (ADR 0004, spec "Logs").
- ADR 0015 section 7 maps the contract statuses for the slots endpoint (404 for inactive and for a
  professional who does not do the service). The create and reschedule handlers map the same statuses
  differently, as the spec requires (409 for inactive, 422 for not offered). Each handler has its own
  mapping table and a test per status.
- Each error is a `static readonly` value in `BookingErrors`, identified by `ReferenceEquals` for metrics, like
  `CatalogErrors` (ADR 0011 section 4).

### 5. Double-booking protection (Q8)

- The exclusion constraint is the **only** guard. The fast-path check (`HasActiveOverlapAsync`, same predicate
  as the constraint, excluding the booking's own id on reschedule) exists to return `slot_taken` cheaply
  and to avoid the cost of a failed insert on the common case. It is never relied on, and a test with the
  fast path disabled proves the constraint alone gives exactly one winner.
- `IBookingUnitOfWork.SaveChangesAsync` returns `Result`. It catches `DbUpdateException` whose inner
  `PostgresException` has `SqlState = 23P01` **and** `ConstraintName = ex_bookings_no_overlap`, and returns
  `booking.conflict.slot_taken`. Other `23P01` and every other exception propagate (ADR 0014 Q15).
  `ConstraintName` is read from the exception, not matched against the message.
- Deadlocks: two inserts or two reschedules that wait on each other's uncommitted tuple can end in `40P01`.
  It is transient: the strategy rolls back and runs the delegate again (budget of section 6). The spec's
  "retry the whole transaction up to 3 times" is exactly that. The first attempt that finds the other
  transaction committed then returns `slot_taken` (a value, not retried). Amended 2026-12-25 (task #166):
  the advisory lock this paragraph deferred is now taken by create (see the amendment at the end).
- The race test is written **before** the guard exists (spec step 6, step 7). #160 adds the constraint and
  must show the same test going from red to green, and from green back to red when the constraint is dropped.

### 6. Transactions port (Q4)

`Slotify.Booking.Application`, no EF Core types:

```csharp
public interface IBookingTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}

public interface IBookingUnitOfWork
{
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}
```

- The contract, the per-attempt steps, the rules for code in `work` and the architecture checks are those of
  ADR 0011 sections 2 to 4 and ADR 0012 sections 2 and 3, unchanged: `ChangeTracker.Clear()` at the start of
  each attempt, a failed `Result` rolls back and is returned as a value, `verifySucceeded` is a required
  parameter that may be `null`, metrics and outcome logs are recorded **outside** the delegate from the
  final `Result<T>`, and there is no `SaveChanges` outside the unit of work and no nested `ExecuteAsync`.
  `BookingDbContext` implements both ports (one implementer, as Catalog); the state and callback are private.
- `IBookingUnitOfWork.SaveChangesAsync` is what `work` calls; it carries the `23P01` translation (section 5).
- **Retry budget (an estimate, not measured, like ADR 0011):** `UseBookingNpgsql` calls
  `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 1 s, errorCodesToAdd: null)`; `BookingModule` keeps
  `settings.DisableRetry = true` on the Aspire side so the module owns the one strategy (ADR 0011 "Task B:
  verification results"). A test asserts both the production registration and the test factory get
  `NpgsqlRetryingExecutionStrategy` with budget 3 and 1 s. Row locks are not held while waiting: each failed
  attempt is rolled back before the delay.
- Verify when implementing (not assumed here): that Npgsql 10.0.4 `IsTransient` is true for `40P01` as it
  is for `40001`, and add the same two interceptor tests as ADR 0011 (transient failure on the first
  statement, and failure after the commit).
- `IBookingTransactions` is a Booking port. A shared cross-module unit of work stays rejected (ADR 0011).

### 7. Idempotency of `POST .../bookings` (Q9, Q10, Q11, Q12)

**Header.** Validated at the API edge before any other work, so a bad key costs no database call:
exactly one `Idempotency-Key` value, 1 to 100 characters, every character in 0x21 to 0x7E (letters, digits and
printable punctuation, no space, no control character, no non-ASCII). Case-sensitive, not trimmed. Same rule
checked again by `ck_idempotency_keys_key` as a backstop. The key is never logged or used as a metric tag.
A typical value is a UUID. The key is scoped by `client_id` from the token, so two clients can use the same
text without any conflict and one client cannot read another's response.

**Canonical hash input.** The string is built and hashed in `Booking.Application`, in one place:

```
v1
{businessId, lower-case "D" format}
{serviceId, same format}
{professionalId, same format}
{startsAt converted to UTC, formatted yyyy-MM-ddTHH:mm:ssZ, invariant culture}
```

joined by `\n`, UTF-8 encoded, SHA-256 (32 bytes, stored as `bytea`). Reasons:

- The **instant** is hashed, not the text: `09:00:00-03:00` and `12:00:00Z` are the same request.
- Not the raw JSON body: property order, whitespace and casing must not change the outcome.
- Not the key (it is already the row identity), and not `client_id` (already in the primary key).
- `v1` lets the format change later without false matches.
- `startsAt` is a grid time (15-minute grid), so seconds are always `00`. Any non-zero seconds, any
  fractional seconds, and an offset with seconds precision are rejected as 400 `invalid_starts_at` before
  hashing. Nothing is silently truncated, so a request never turns into `slot_not_offered` by rounding.

**Order of the create handler.** The replay check comes before every other read, so a retry never depends
on the current state of Catalog:

1. At the edge: validate the header and the body (400s).
2. **Replay fast path, outside the transaction:** a plain read of `(client_id, idempotency_key)`. Row found
   with `response_body` set: same `request_hash` returns the saved body as `Replayed` (201); a different
   hash returns 409 `idempotency_key_reused`. The Catalog is not called. This is what makes a retry after a
   timeout return the original 201 even if, meanwhile, the service was deactivated, the schedule changed or
   the start time passed.
3. Row not found: `ISchedulingReadContract` read and the offered-slot check (section 10), mapped as in
   section 4.
4. The transaction below. It stays authoritative: step 2 is only an optimization and a guard against a
   stale Catalog read for retries. If a concurrent request with the same key was in flight at step 2 (not yet
   committed, so not visible), this request reaches the transaction, waits on the insert of step 1 below, and
   then replays or returns `idempotency_key_reused` from step 3 below. If that first request rolled back,
   this one inserts the key and creates the booking from its own Catalog read.

**Algorithm (the transaction).** One `READ COMMITTED` transaction through `IBookingTransactions`:

1. `INSERT INTO booking.idempotency_keys (...) VALUES (...) ON CONFLICT DO NOTHING`, run as raw SQL and the
   rows affected are read. If another transaction is inserting the same key, PostgreSQL waits for it to finish.
   If it committed, this statement inserts nothing; if it rolled back, this statement inserts.
2. Inserted (rows affected = 1): fast-path overlap check, create the `Reservation`, `SaveChangesAsync`
   (constraint translation), then store the response body in the same row (an `UPDATE`) and commit. The
   response is built from the aggregate; it is the body of section 11.
3. Not inserted: read the existing row in a new statement (it is visible now). Same `request_hash`:
   return the saved body as a `Replayed` outcome (the API answers 201 with a `Location` rebuilt from the stored id). Different
   hash: `booking.conflict.idempotency_key_reused` (409).

A failed creation (`slot_taken`, a business rule, an exception) rolls back the key with the booking, so the client
can try again with the same key (spec). A request that arrives while the first is in flight blocks on step 1
and then replays its result, so 20 simultaneous identical requests give 20 responses with one booking id and
one row (spec step 7).

**Response storage.** The body is stored as the original 201 body (section 11), not rebuilt from the row.
Stored as `jsonb`, so a replay is equivalent JSON, not byte-identical (key order and whitespace may differ;
the values are the same). The `Location` header is not stored; it is rebuilt from `id`. A replay therefore always shows the booking as it was created; to see the current state the client
calls `GET /v1/booking/bookings/{id}`. The stored body has ids, instants (UTC), the copied service fields and
the status; no names of people (LGPD), and it is deleted with the key.

**Cleanup (Q12).** A `BackgroundService` in `Booking.Infrastructure` deletes rows with `created_at` older than
24 h every 15 minutes, with `ExecuteDeleteAsync` over `ix_idempotency_keys_created_at`, time from `TimeProvider`
**[choice]**. It is safe with several instances (a concurrent delete of the same rows is harmless). It
records the number of rows deleted (section 12). After 24 h the same key creates a new booking, but only if the
slot is still free: the constraint keeps the double-booking guarantee even when the key has expired.

### 8. Locks and who may act (Q13, Q14, Q18)

- **Create:** no row lock on `bookings`. The idempotency key row serializes identical requests; the exclusion
  constraint serializes different requests for overlapping times (the second waits for the first, then fails
  with `23P01` or, if the first rolled back, succeeds).
- **Cancel and reschedule:** `IReservationRepository.GetForUpdateAsync(id)` runs
  `SELECT * FROM booking.bookings WHERE id = {id} FOR NO KEY UPDATE`, as the first statement of `work`,
  using `FromSql` like `BusinessRepository` (ADR 0014 Q3). Two concurrent changes of one booking queue on it,
  so the second one sees the first's committed row (status, time, version) and applies its rules to fresh
  data: this is what stops a cancel and a reschedule from both acting on old data (spec step 8).
  - `FOR NO KEY UPDATE`, not `FOR UPDATE`: nothing changes the primary key of a booking, and the weaker mode
    does not conflict with `FOR KEY SHARE`. No table has a foreign key to `bookings` today and Payments will
    reach it through the contract, so the difference is academic now, but the same rule as ADR 0014 keeps the
    code uniform. The plain `UPDATE` that follows takes the same strength of lock.
  - No `NOWAIT` or `SKIP LOCKED`: waiting is correct, the lock is held for one short transaction.
- **Lock order.** In a flow there is exactly one explicit lock (the booking row), taken first. The business
  owner check (`IBusinessOwnership`) and the Catalog read are done **before** the transaction opens and are
  never inside it, so no Catalog connection is used while a Booking row lock is held. A future flow that
  needs two Booking locks must take them in ascending `id` order, and needs an amendment of this ADR.
- **Implicit locks.** The exclusion check waits on other transactions' uncommitted tuples. Two reschedules that swap
  slots, or a create and a reschedule that each wait for the other, can deadlock; PostgreSQL aborts one with
  `40P01`, and the strategy reruns it (section 5).
- **Who is the actor (Q18).** Done before the transaction with a read of the booking (no lock):
  1. No row: 404 `booking.not_found.booking`.
  2. `client_id == userId` and the user does not own the business: actor **client**.
  3. `IBusinessOwnership.IsOwnerOfAsync(business_id, userId)`: actor **owner**.
  4. Otherwise 404 `booking.not_found.booking` (same response as a missing id).

  `business_id` and `client_id` never change, so this authorization stays valid under the lock. The check
  uses the relation to the booking, not only the role claim (ADR 0006 section 1). The policy on the route
  is `authenticated` (any role) for cancel and reschedule; `client` for create and the own-bookings list;
  `owner` for the business list.

### 9. Cancel and reschedule rules, and the commit-unknown strategy (Q15, Q17)

Time is `TimeProvider.GetUtcNow()` read **inside** `work` after the lock, so waiting for the lock counts.

**Cancel** (`POST /bookings/{id}/cancel`, 204):

1. Lock, 404 if the row is gone.
2. `cancelled`: success, **unchanged** (204, nothing written, original `cancelled_by` kept).
3. `expired`: 409 `booking_not_active` (and `pending`, see section 2).
4. `now >= starts_at`: 422 `booking_already_started`, for every actor (D5: the owner may act "until the booking starts").
5. Actor is client and `now > starts_at - 2 hours`: 422 `change_window_closed`. Exactly 2 hours before is allowed.
6. `Cancel(actor, now)`: `status = cancelled`, `cancelled_at`, `cancelled_by`, `version + 1`. Save, commit. The slot is free as
   soon as the commit lands, because cancelled rows are outside the constraint's `WHERE`.

**Reschedule** (`POST /bookings/{id}/reschedule` with `{ startsAt, professionalId? }`, 200 with the booking):

Before the transaction: read the booking (section 8), call `ISchedulingReadContract` once with `ServiceId`
and the target `professionalId` (the request's, or the booking's current one) for the local days around
`startsAt` (see below), run the calculator with **no busy periods** and **the booking's stored
`duration_minutes`**, not the service's current duration, and require that `startsAt` equals the start of an
offered slot of that professional. Failures map as in section 4. Inside `work`:

1. Lock, 404 if the row is gone.
2. `cancelled` or `expired`: 409 `booking_not_active` (only `confirmed` can be rescheduled).
3. Same `starts_at` and same professional as the target: success, **unchanged** (200, nothing written, `version` kept).
4. `now >= starts_at` (the *current* start): 422 `booking_already_started`.
5. Actor is client and `now > starts_at - 2 hours` (the *current* start): 422 `change_window_closed`.
6. Fast-path overlap check excluding the booking's own id: 409 `slot_taken`.
7. `Reschedule(target start, end = start + stored duration, professional)`, `version + 1`. A single `UPDATE`;
   a `23P01` becomes `slot_taken` and the booking keeps its old slot. Save, commit.

- Step 3 is **before** steps 4 and 5 on purpose. A client may move a booking to a slot less than 2 hours
  away (the window is measured on the current start, and the new slot only has to be offered). If the commit
  of such a move is unknown and the strategy reruns the delegate, the rerun sees the new start as current; a
  window check first would answer 422 for a reschedule that actually succeeded. With step 3 first, the rerun
  returns success, unchanged.
- Consequence of that order, accepted: a reschedule whose target equals the current start and professional
  returns 200 unchanged even when the booking has already started or the client's window is closed, where a
  real move would be 422. Nothing is written, so no rule is bypassed in effect; the alternative (window
  checks first) would break the commit-unknown rerun described above.
- The booking's own current time is not a conflict: the offered-slot check ignores busy periods, the fast
  path excludes the booking's own id, and an exclusion constraint does not compare a row with the version of
  itself it replaces, so a 15-minute move inside the old slot works.
- The calculator input for the offered check is a window of UTC date of `startsAt` minus one day to plus one
  day (at most three days, inside the contract's 62), then the date used is the business-local date of
  `startsAt` in the business zone. This covers every zone (UTC offsets go up to +14 h) without knowing the
  zone before the read. The create handler uses the same window.

**Commit-unknown strategy per handler (ADR 0011 section 5):**

| Handler | `T` | `verifySucceeded` | Why |
|---------|-----|-------------------|-----|
| Create | the stored response and a `Replayed` flag | `null` | A rerun after a commit that succeeded hits step 1 of section 7: the key exists with the same hash, and the saved body is returned. The key **is** the verification. Known consequence: the metric then says `replayed` instead of `created` |
| Cancel | outcome (`Cancelled` or `Unchanged`) | `null` | A rerun sees `cancelled` and succeeds (step 2). Known consequence: the metric says `unchanged` instead of `cancelled` (same as ADR 0011 reactivation) |
| Reschedule | the booking and an outcome | `null` | A rerun sees the target already applied and succeeds unchanged (step 3, which comes before the window checks for that reason). Metric says `unchanged` |

No handler needs a query to verify. Each is documented again in a test that runs `work` twice with the shared
fake of ADR 0011 task A (`FakeBookingTransactions`) and with the commit-interceptor test of section 6.

### 10. The accepted check-then-act gap (Q16)

The create and reschedule handlers call `ISchedulingReadContract` (and `IBusinessOwnership`) **before**
`IBookingTransactions.ExecuteAsync` (for create, only after the replay fast path of section 7 found no
key), and these reads are not repeated on a retry. Between the Catalog
read and the commit (normally milliseconds; at worst the retry budget of section 6, a few seconds), the owner
can deactivate the service, change the working hours or add a day off. The booking is still created.

- Why accepted: the data lives in another module's schema and connection (ADR 0003, spec "Modules"), so it
  cannot be read inside Booking's transaction or locked by it. A read inside `work` would also run once per
  retry and keep a Booking row lock while waiting for another module. The spec already accepts the same
  effect for a schedule edit made a second later ("Changing hours or adding a day off never cancels existing
  bookings. The owner sees them in the booking list"), so the gap is the same rule with a shorter window.
- What the gap never allows: a double booking (the constraint) or a booking in the past or beyond
  the horizon by more than the same few seconds.
- Rejected: a Catalog version token checked inside the transaction (needs a Catalog read contract of its own,
  a second source of truth and retry logic for a harm the product accepts), and a distributed lock.
- A test documents it: the contract fake changes between the read and the transaction, and the booking is
  created.

### 11. HTTP contract (Q19, Q20)

All under `/v1/booking/`, JSON, kebab-case routes. Booking representation, used in every body below and
stored for replay:

```json
{
  "id": "0197c2a0-3b1e-7c3a-9f10-2f6c5d8e4a11",
  "businessId": "...",
  "professionalId": "...",
  "serviceId": "...",
  "clientId": "...",
  "status": "confirmed",
  "startsAt": "2027-01-15T12:00:00Z",
  "endsAt": "2027-01-15T13:00:00Z",
  "service": { "name": "Haircut", "durationMinutes": 60, "priceInCents": 5001, "currency": "BRL" },
  "createdAt": "2026-12-24T10:00:00Z"
}
```

| Route | Who | Success | Errors |
|-------|-----|---------|--------|
| `POST /businesses/{businessId}/bookings` body `{ serviceId, professionalId, startsAt }`, header `Idempotency-Key` | `client` | 201, `Location: /v1/booking/bookings/{id}`; a replay is also 201 | 400 (key, starts, request); 401; 403; 404 business, service, professional; 409 `item_inactive`, `slot_taken`, `idempotency_key_reused`; 422 `slot_not_offered`, `service_not_offered`, `unknown_time_zone` |
| `GET /bookings/{bookingId}` | its client or the business owner | 200 | 401; 404 `booking` |
| `GET /bookings` | `client`, own bookings | 200 | 401; 403 |
| `GET /businesses/{businessId}/bookings?from=&to=&professionalId=` | `owner` of the business | 200 | 400 `invalid_range`; 401; 403; 404 `business` |
| `POST /bookings/{bookingId}/cancel` | its client or the business owner | 204, safe to repeat | 401; 404; 409 `booking_not_active`; 422 `change_window_closed`, `booking_already_started` |
| `POST /bookings/{bookingId}/reschedule` body `{ startsAt, professionalId? }` | its client or the business owner | 200 with the booking | 400; 401; 404; 409 `item_inactive`, `booking_not_active`, `slot_taken`; 422 `slot_not_offered`, `service_not_offered`, `change_window_closed`, `booking_already_started`, `unknown_time_zone` |

- The client id comes from the token, never from the body (spec). The body of `POST` has no `clientId`.
- Paging and the maximum size of the two list endpoints are decided by the tasks that implement them (#167
  for the owner list); this ADR only fixes the index (section 3) and the item shape. Their limits are an open question.
- Every endpoint documents its codes with `ProducesProblem` and the `Idempotency-Key` header in OpenAPI
  (definition of done of the config and spec step 12). The create example shows the header and a replay.
- Instants in booking bodies are UTC (Q20).

### 12. Metrics (Q22)

Meter `Slotify.Booking` (introduced by ADR 0015, registered in ServiceDefaults). Counters are recorded once
per request **outside** the `work` delegate, from the final result (ADR 0011 section 4). Tag values are
closed sets, never ids, keys or names.

| Counter | Tags | `outcome` / values | Added by |
|---------|------|--------------------|----------|
| `slotify.booking.bookings_created` | `outcome` | `created`, `replayed`, `invalid_request`, `invalid_starts_at`, `business_not_found`, `service_not_found`, `professional_not_found`, `item_inactive`, `slot_not_offered`, `service_not_offered`, `slot_taken`, `idempotency_key_reused`, `unknown_time_zone` | create task |
| `slotify.booking.bookings_cancelled` | `outcome`, `actor` | outcome: `cancelled`, `unchanged`, `not_found`, `booking_not_active`, `booking_already_started`, `change_window_closed`; actor: `client`, `owner` (omitted when not found) | cancel task |
| `slotify.booking.bookings_rescheduled` | `outcome`, `actor` | outcome: `rescheduled`, `unchanged`, `not_found`, `booking_not_active`, `item_inactive`, `slot_not_offered`, `service_not_offered`, `slot_taken`, `booking_already_started`, `change_window_closed`, `unknown_time_zone` | reschedule task |
| `slotify.booking.bookings_read` | `operation`, `outcome` | operation: `get`, `list_client`, `list_business`; outcome: `success`, `not_found`, `invalid_range` | read tasks |
| `slotify.booking.slot_conflicts` | `operation`, `detected_by` | operation: `create`, `reschedule`; detected_by: `check` (fast path), `constraint` (`23P01`). Counts each `slot_taken`; the ratio shows whether the guard the spec stresses is what actually decides | #160 |
| `slotify.booking.idempotency_keys_purged` | none | adds the number of rows each cleanup run deleted | cleanup task |

- `slotify.booking.slot_searches` (ADR 0015) is unchanged: its `unknown_time_zone` outcome stays, only the
  error code behind it changes (Q21).
- Reads, and the handlers' structured logs, carry ids only (spec "Logs"). The `Idempotency-Key` value, names
  and the zone input are never logged.
- Names follow ADR 0014's plural-noun counter style.

### 13. Order of work for the implementing tasks (not code in this ADR)

1. Domain (`Reservation`, status, errors), the port interfaces, the migration for `bookings`
   **without** the exclusion constraint, create handler **without** the idempotency key and without the
   fast path, and the race test (100 clients, one slot) **failing** (spec step 6).
2. #160: the exclusion constraint, the `23P01` translation, `slot_taken`; the race test goes green and
   dropping the constraint turns it red again (spec step 7).
3. The idempotency table, header validation, hash, replay, cleanup.
4. Cancel and reschedule, with a fake clock for the 2 hours boundary (2 h 00 m 00 s accepted, 1 h 59 m 59 s
   rejected), the owner cancelling 30 minutes before the start, and two reschedules racing for one free slot (one
   200, one 409).
5. #174 and #175 add `pending`, `expired` and `expires_at` without touching `ck_bookings_status` or this ADR's
   transition table.

## Alternatives considered

- **Name the class `Booking`.** Rejected for CS0118 (Q1). **`BookingEntity`, `BookingAggregate`:** type-in-name
  noise that the rest of the repo avoids; `Reservation` is a real domain word. **`Appointment`:** a good
  word too, but "reservation" matches the module description ("availability and reservations", config).
- **Spec's 400 and 409 for the four business-rule errors.** Rejected for ADR 0004 (section 4). Keeping the
  spec's table would make `booking_already_started` a 409 although retrying after a reload can never succeed,
  and would give two meanings to 409.
- **Add statuses with each step (a check constraint per migration).** Rejected: #175 would have to alter
  `ck_bookings_status` and the exclusion `WHERE` under load. Defining all four now costs nothing.
- **Enum column or PostgreSQL enum type.** Rejected: `text` with a check is simpler to alter and to read.
- **`xmin` as the concurrency token.** Rejected: step 10 needs a stable, readable `version` in events, and
  `xmin` is a transaction id, not a counter, and changes on any rewrite of the row, including an update that changes nothing.
- **`FOR UPDATE` on the booking row.** Works, but is stronger than needed (section 8).
- **A transaction advisory lock on the professional before every insert.** It serializes all bookings of a
  professional and can hide the constraint. Originally rejected until a load test showed deadlocks; adopted
  by the amendment of 2026-12-25 (task #166), placed after the fast-path check so the constraint stays the guard.
- **Serializable isolation.** It would move conflict detection from the constraint into retries on `40001`
  for every write. The constraint is simpler and stronger. Rejected (as in ADR 0011).
- **Hash of the raw request body.** Rejected: whitespace and property order would turn a retry into
  `idempotency_key_reused` (section 7).
- **Store only the booking id and rebuild the replay.** Rejected: the replay would drift from the original
  response after a cancel, and would need a read of the aggregate.
- **Key rows without expiry, or deleted at commit.** Rejected: the first grows forever; the second does not
  protect a retry. 24 h as in the spec.
- **A `UNIQUE` key insert with `INSERT ... SELECT ... WHERE NOT EXISTS`.** Rejected: `ON CONFLICT DO NOTHING`
  is the documented way to make concurrent inserters wait on each other.
- **Catalog read inside the delegate.** Rejected (section 10).
- **Verifying the commit with a query (`verifySucceeded` that looks for the booking).** Rejected: for all
  three handlers the rerun is already a safe no-op or replay.
- **Idempotency key for cancel and reschedule.** Rejected: cancel is idempotent by its definition, and a
  repeated reschedule returns success unchanged (section 9). A key adds a table for no new guarantee.
- **Owner or client decided from the role claim.** Rejected: ADR 0006 section 1; a role alone never gives
  access to a business.
- **UTC and the zone offset both in booking bodies.** Rejected for reads: it needs a Catalog call per read
  (Q20).

## Consequences

- A new table with a gist exclusion constraint makes double booking impossible regardless of application
  code, which is the product's core claim. The constraint depends on `btree_gist` and on the `[)` range.
- The C# type is `Reservation` while everything users see says "booking". New developers will ask; the
  answer is this ADR and CS0118.
- Create is one `INSERT ... ON CONFLICT` plus one booking insert plus one `UPDATE` of the key row in a single
  transaction; a retried client request costs one read of the key and no Catalog call (replay fast path).
- A crashed client that retries with the same key within 24 h always gets the same booking; after 24 h the key is
  forgotten and only the constraint protects the slot.
- Cancel, reschedule and their retries are safe after an unknown commit without a verification query, but the
  metric can say `unchanged` or `replayed` for an operation that really happened (accepted, as in ADR 0011).
- Bookings created in the gap of section 10 can sit on a time that is no longer offered. The owner sees them in
  the list; nothing cancels them.
- `Slotify.Booking.Tests` needs the Testcontainers fixture to run `btree_gist` in `public`; the existing
  ones already do for Catalog.
- ADR 0015's slots endpoint (#151, #152) uses the codes of this ADR for `unknown_time_zone` (Q21) and for a
  missing business (`booking.not_found.business`), instead of the ones in its section 7. The `slot_searches` outcomes
  are unchanged.
- #175 adds `expires_at` and its own check (`pending` implies it is set) in a later migration; this table
  does not reserve the column.

## Open questions for the human

1. **Q18, an owner who is also the booking's client** gets the owner rules (cancel until the start). The
   alternative is the stricter client rule when `client_id == userId`. Which one?
2. **Q12, cleanup every 15 minutes** and **deleting in one statement**. Confirm, or ask for a batch size or a
   different interval.
3. **Q20, UTC instants in booking bodies.** Confirm, or choose to add the business offset (a Catalog call per
   read, or a stored `time_zone` column on `bookings`).
4. **Section 11, list endpoints:** default and maximum range, and paging (keyset on `(starts_at, id)`) are
   not decided here. Should this ADR set them (for example a 62-day maximum like the contract) before #167?
5. **Section 3, `cancelled_by`** stores the user id only. Is a stored role (`client`, `owner`) wanted for step 9's
   refund (D4) and step 10, or is it derivable from the booking's `client_id`?
6. **Section 3, the unexpected `DbUpdateConcurrencyException` is a 500.** Alternative: translate it to 409
   `booking_not_active`, hiding a missed lock. Confirm the 500.
7. **Section 7, `idempotency_key` instead of `key`** as the column name (the spec says `key`).
8. **Section 6, `40P01` as transient** is assumed from Npgsql's list and must be verified by the task, as ADR 0011
   did for `40001`.
9. **Section 9, no lock timeout.** A cancel or reschedule waits for the row lock without a limit (the
   holder's transaction is short). Add `SET LOCAL lock_timeout` (mapped to 503 or a retry), or leave it?
10. **Q21 changes a code proposed in ADR 0015** (`booking.slots.unknown_time_zone` to
    `booking.business.unknown_time_zone`). Confirm, and say whether ADR 0015's text should be edited in this PR
    or when #151 lands. Until answered, #151, #152 and the other dependent tasks follow ADR 0016's codes.
11. **Numbering.** 0016 is provisional and is assigned at merge time.

## Amendment 2026-12-25 (task #166): advisory lock on create

- Create now takes `pg_advisory_xact_lock(hashtextextended(professional_id, 0))` inside the same
  transaction and execution strategy as the rest of the handler. It is released at commit or rollback.
- The lock sits after the fast-path overlap check and before the insert. It only removes the `40P01`
  deadlocks; the exclusion constraint is still the guard. A loser that waits on the lock then fails the insert
  with `23P01`, which becomes 409 `slot_taken` from the constraint, not from the fast path.
- Create bookings for one professional are now serialized. Cancel and reschedule are unchanged (booking row
  lock only).
- Trigger: the race test with 20 clients on overlapping start times hit `40P01` deadlocks. 19 of the 20
  clients got 500, because 3 retries were not enough.
- The mutation test (race with the constraint dropped) no longer depends on timing. Its host replaces the
  repository with the test-only `NoFastPathRepository` decorator, which skips the fast-path overlap check but
  keeps the real advisory lock. Without the fast path and without the constraint, the lock serializes the
  requests and each one inserts, so more than one row and more than one 201 always result. Without this
  bypass, requests that arrive staggered under load were rejected by the fast path and the test was flaky.
  Production code is unchanged.
- Lock order (Q14): create takes the idempotency key row, then the advisory lock on the professional, then
  inserts the booking. Cancel and reschedule take only the booking row lock. Nothing takes the advisory lock
  after another lock held by a different flow, so no cycle is possible.
- This replaces the text of Q13, Q14, section 5 (deadlocks) and the alternatives entry on the advisory lock.
