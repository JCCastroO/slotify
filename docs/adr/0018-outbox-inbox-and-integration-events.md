# 0018. Messaging: the outbox, the inbox and integration events

- Status: Proposed (draft, needs human approval in PR review)
- Date: 2026-12-26
- Related: issue #188 (needs-design); spec `docs/specs/001-project.md` step 10 and D6. Depends on #174 (ADR 0017).
  Feeds #189, #190, #191, #192, #193, #194, #195, #196, #198, #199, #211 and #213
- Amends: ADR 0001, 0002, 0003 and 0004 ("no new projects", section 1), ADR 0015 (Q9 and section 3: `Catalog.Contracts`
  may now reference the abstractions project, and nothing else) and ADR 0017 (section 9)
- Builds on: ADR 0011 and 0012 (transactions port), 0016 (`version`, locks, metrics), 0017 (charges, deposit)
- Number: **0018 is provisional.** Numbers are assigned at merge time
- Human approval: **Approved by: [pending human review]. Date: [pending]**. Items marked **[confirmed]** were
  decided by the human on 2026-12-23 (D6, two shared messaging projects, tables in each module's schema, a new
  ADR amends "no new projects"). Items marked **[choice]** were picked by the author and need an explicit
  answer. The rest follows the spec, the task or the architect's notes
- OpenAPI (definition of done): **not applicable**. No route, request or response changes in this ADR
- This task adds **no code**. The ADR specifies the two projects; #189 creates them

## Decisions taken

All rows are proposals until the approval line above is filled.

| # | Question | Decision |
|---|----------|----------|
| Q1 | D6: library or own code **[confirmed]** | The outbox and inbox are written by hand. No messaging library. RabbitMQ is not used: delivery is in process |
| Q2 | Project layout **[confirmed]** | Two shared projects, `Slotify.BuildingBlocks.Messaging` and `Slotify.BuildingBlocks.Messaging.EntityFrameworkCore`. The human explicitly overrides "no new projects" for these two (section 1) |
| Q3 | Tables **[confirmed]** | Code is shared, data is not. Each module has its own `outbox_messages` and `inbox_messages` in its own schema, its own migrations and its own `DbContext` |
| Q4 | Architecture rules for the shared projects | Section 2. Module Contracts may reference the abstractions project **[choice]** |
| Q5 | Event types and envelope | Plain records in the producer's `Contracts`. Common envelope: `messageId`, `occurredAt`. No names, no emails (section 3) |
| Q6 | Event type naming | A stable string `<module>.<event>.v<n>`, for example `booking.booking_confirmed.v1`. Never the CLR name (section 3) |
| Q7 | Serialization, versions, ordering | `System.Text.Json`, camelCase. No ordering guarantee; consumers compare the booking `version` (section 4) |
| Q8 | Consumer registration | `IIntegrationEventHandler<T>` in the consumer's Application, registered with a stable consumer name (section 5) |
| Q9 | Lock or lease **[choice]** | A **lease**: a short `FOR UPDATE SKIP LOCKED` claim pushes `next_attempt_at` forward; consumers run outside the dispatcher's transaction (section 6) |
| Q10 | Batch and timing **[choice]** | Poll 1 s, batch 20, lease 60 s, 10 s delivery timeout per message (section 6) |
| Q11 | Backoff and dead letters | 6 attempts: retries after 1 min, 5 min, 15 min, 1 h, 6 h; the 6th failure makes the message `dead`. Replay is manual SQL (section 7) |
| Q12 | No consumer, unknown type **[choice]** | The message is **not claimed**: it stays `pending`. It is never marked processed without a consumer (section 7) |
| Q13 | Refund after a cancellation **[choice]** | Payments consumes `BookingCancelled`, as ADR 0017 section 1 says (section 9) |
| Q14 | New producer and consumer | Catalog becomes a producer (#211, `ProfessionalLinked`) and Identity a consumer (#213) |
| Q15 | Metrics, cleanup, logs | Section 10. `last_error` holds the exception type and SqlState only |
| Q16 | What Notifications reads when it sends **[choice]** | The address from `Identity.Contracts` (#197), plus two new reads: the booked service name from `Booking.Contracts` and the time zone from `Catalog.Contracts` (section 3, open question 10) |

## Context

- Step 9 confirms a booking with a direct call, `IBookingDepositContract.ConfirmPaidAsync` (ADR 0017). Step 10
  replaces it with `PaymentConfirmed` through an outbox, and adds events for email and refunds.
- Three modules produce events (Payments, Booking, Catalog) and four consume them (Booking, Payments,
  Notifications, Identity). Without shared code there would be 3 dispatchers and 4 inboxes.
- `ProjectReferenceRules` recognises only `Slotify.<module>.<layer>` names, and skips every other project both
  as source and as target. A new shared project is **unguarded until new rules exist**.
- ADR 0002 section 6 already puts integration events as plain records in `<Module>.Contracts`, published
  through the outbox and an in-process bus, and leaves the bus to a later ADR. This is that ADR.

## Decision

### 1. The two projects, and what is amended (Q2, Q3)

Both live in `src/building-blocks/`.

| Project | References | Holds |
|---------|------------|-------|
| `Slotify.BuildingBlocks.Messaging` | no project, no package, no framework | `IIntegrationEvent`, `IIntegrationEventHandler<T>`, the type-name registry, the consumer descriptor, the backoff policy |
| `Slotify.BuildingBlocks.Messaging.EntityFrameworkCore` | the project above; EF Core, `.Relational`, Npgsql EF; `Microsoft.AspNetCore.App` (hosting, DI, logging, options), as module Infrastructure does | outbox and inbox entity configuration taking the schema, outbox writer, inbox insert, the dispatcher loop and hosted service, DI registration, outbox and inbox metrics |

No new package version is pinned. **No new test project**: tests of the shared code go in the existing module
test projects that use it **[choice]**.

**Amendments.** Each older ADR says "no new projects". That ban is lifted **for these two projects only**. Any
other new project still needs the human's approval.

| ADR | Amended | Stays as it was |
|-----|---------|-----------------|
| 0001 | "No new projects" | The rejected `Slotify.BuildingBlocks` shared kernel (re-export of `Result<T>`, shared error catalogue) stays rejected. `Divino.OperationResult` is referenced directly by module projects; shared projects do not reference it. Domain primitives stay per module |
| 0002 | "No new projects"; decision 4, "no shared project exists" | `Slotify.BuildingBlocks.Application` stays dropped. Shared pipeline behaviors stay a later decision and do not go into these projects. MediatR is not referenced by them |
| 0003 | "No new projects"; decision 6 (who references EF Core and Npgsql) now also allows the EntityFrameworkCore project | One `DbContext` and one schema per module. No shared test project. A migration worker project still needs approval |
| 0004 | "No new projects" | Point 7: Api tests stay in the existing module test projects |

ADR 0011 rejected a generic unit of work shared by all modules. **It stays rejected.** Only plumbing is shared:
there is no shared `DbContext`, no shared transactions port and no cross-module transaction. Each module keeps
`I<Module>Transactions`. The dispatcher declares a small interface, "run this delegate in your transaction",
which each producer's Infrastructure implements by calling its own port with `verifySucceeded: null`.

### 2. Architecture tests (Q4)

All in `tests/Slotify.Architecture.Tests`, which gets a `ProjectReference` to both shared projects.
"Abstractions" is `Slotify.BuildingBlocks.Messaging`; "EF project" is the other one. #189 adds rules 1 to 7
(including the relaxed assertion of rule 7); #192 adds rule 8. `BookingDepositContractTests` also asserts that
`ConfirmPaidResult` is exported: **#193**, which removes the type, removes that assertion.

| # | Rule | Where |
|---|------|-------|
| 1 | Shared projects reference no module. Abstractions references no project; the EF project references only abstractions | `ProjectReferenceRules`: new `SharedProjectViolations`; `SolutionFiles`: new `SourceProjectReferences()` covering every project in `src` |
| 2 | Who may reference them. Domain: neither. Application and Contracts: abstractions only. Infrastructure and `Slotify.Api`: both. ServiceDefaults and AppHost: neither | The same new method |
| 3 | Abstractions has no `PackageReference` and no `FrameworkReference` | `PackageReferenceRules` and `FrameworkReferenceRules` |
| 4 | EF Core and Npgsql are also allowed in the EF project, matched by exact name. Without this, `DataAccessViolations` fails | `PackageReferenceRules.DataAccessViolations` |
| 5 | No type of a shared assembly depends on `Slotify.<module>`. Domain depends on nothing in `Slotify.BuildingBlocks`; Application and Contracts depend on nothing in the EF project | New `BuildingBlocksTests` (NetArchTest), looping over `Modules.Names` |
| 6 | Shared assemblies have an `AssemblyReference` marker and their types live in the project's namespace | `AssemblyGuardTests` |
| 7 | `Slotify.Booking.Contracts` references nothing **except abstractions** (today: nothing) | `BookingDepositContractTests` |
| 8 | Every `IIntegrationEvent` is a sealed record in a `Contracts` assembly; its type name matches `^<that module>\.[a-z0-9_]+\.v[1-9][0-9]*$` and is unique; no property name contains `Email` or `Name`; no `string` property outside a reviewed allow-list (empty today) | New `IntegrationEventTests` |

`ModuleBoundaryTests`, `LayerTests` and the `Modules` class need no change: the shared projects are not modules.
The rules on MediatR and `Divino.OperationResult` already cover them. `ServiceDefaultsMetersTests` gets
`Slotify.Notifications` when that meter is added (#198).

**Proving each rule can fail.** Rules 1 to 4 are pure functions over dictionaries: each forbidden case gets a
`[Theory]` row that expects one violation, as `ProjectReferenceTests` does. One fact asserts that the scan finds
both shared projects, so a rename cannot make the rules pass with nothing to check. Rules 5 and 6 assert that
the set of types is not empty, and the PR records one deliberate bad reference that turned each red. Rules 7
and 8 are functions applied to the real types, plus a test-only bad type (an `Email` property, a wrong type
name) that must be reported.

### 3. Events, envelope and names (Q5, Q6)

The envelope is the interface `IIntegrationEvent { Guid MessageId; DateTimeOffset OccurredAt; }`. `bookingId`
and `version` are **not** in it: `ProfessionalLinked` has no booking, and `PaymentConfirmed` has no booking
version. Events are sealed records that implement it, with no base class and no MediatR type. The producer
creates `messageId` with `Guid.CreateVersion7()`; it is also the outbox row id.

| Record (in the producer's `Contracts`) | Type name | Fields after `MessageId`, `OccurredAt` | Consumers |
|----------------------------------------|-----------|----------------------------------------|-----------|
| `PaymentConfirmed` | `payments.payment_confirmed.v1` | `BookingId`, `PaidAt` | Booking |
| `BookingConfirmed` | `booking.booking_confirmed.v1` | booking fields | Notifications |
| `BookingRescheduled` | `booking.booking_rescheduled.v1` | booking fields | Notifications |
| `BookingCancelled` | `booking.booking_cancelled.v1` | booking fields | Notifications, Payments |
| `DepositRefundRequested` | `booking.deposit_refund_requested.v1` | `BookingId`, `Version`, `Reason` (enum: `TooLate`, `NotPending`) | Payments |
| `ProfessionalLinked` | `catalog.professional_linked.v1` | `BusinessId`, `ProfessionalId`, `UserId` | Identity |

"Booking fields" are `BookingId`, `Version`, `BusinessId`, `ClientId`, `StartsAt`, `EndsAt`: ids and instants,
so Notifications can schedule without a synchronous call. No event carries a name or an email.

At send time (#200) Notifications reads the rest through contracts **[choice]**:

- Address: `IUserEmailLookup.GetEmailAsync(clientId)` in `Identity.Contracts` (#197).
- Service name: a new read in `Booking.Contracts`, by `bookingId`, returning the name copied onto the booking
  (ADR 0016). So events need no `ServiceId`, and a later rename does not change what the client booked.
- Time zone: a new read in `Catalog.Contracts`, by `businessId`. `ISchedulingReadContract` does not fit: it
  needs a date range and refuses inactive services and professionals.

No issue lists the two new reads; #200 should add them.

- Each record has `public const string TypeName`. The producer's Infrastructure registers it at startup.
- A duplicate name or type fails at startup. `Enqueue` of an unregistered type throws.
- A type name is never changed or reused. Renaming the class or namespace changes nothing on the wire.

### 4. Serialization, versions and ordering (Q7)

- `System.Text.Json` with web defaults (camelCase), enums as strings, instants in UTC, and required constructor
  parameters enforced (`RespectRequiredConstructorParameters`), so a missing field fails instead of becoming
  an empty value. The payload is `jsonb`.
- `.v1` is the **schema** version of the event. Within one version only optional properties may be added;
  unknown properties are ignored. A removed, renamed or re-interpreted property needs a new `.v2` record and
  name; every consumer handles `.v2` before the producer sends it, and `.v1` stays registered until no
  `.v1` row is `pending` or `dead`.
- `version` is the **booking's** version (ADR 0016) after the change the event reports. It has nothing to do
  with `.v1`.
- **No ordering is guaranteed**: retries and two instances reorder messages. A consumer of booking state keeps
  the latest `version` seen per booking and does not apply an older one (open question 6).

### 5. Writing, consuming and registering (Q8)

**Producer.** Each producer's Application declares `I<Module>Outbox.Enqueue(IIntegrationEvent)`. Its
Infrastructure adds the row to the module's `DbContext`, so the row commits with the business change. The row
starts with `status = 'pending'`, `attempts = 0` and `next_attempt_at = occurred_at`. Call it
inside the `ExecuteAsync` delegate (or before the single `SaveChanges`), because the strategy clears the change
tracker on each attempt.

**Consumer.** A handler in the consumer's Application implements
`IIntegrationEventHandler<T> { Task HandleAsync(T message, CancellationToken ct); }`. Its Infrastructure
registers it with a stable consumer name, `<module>.<event>` (for example `booking.payment_confirmed`), never
the CLR name. The consumer's Application references the producer's `Contracts`. The producer knows no consumer.

Each handler runs one transaction of its own module:

1. `I<Module>Inbox.TryAddAsync(messageId, consumer)`, an `INSERT ... ON CONFLICT DO NOTHING`. No row inserted
   means a duplicate: stop, successfully.
2. Do the work, including any event it produces.
3. Commit. A rollback removes the inbox row too, so a retry runs the work again.

`verifySucceeded` is `null`: after an unknown commit the rerun finds the inbox row. Returning normally means
"done", and business outcomes (a late payment) are done. Anything that must be retried throws.

`ExecuteAsync` returns a `Result<T>` and rolls back on failure, but `HandleAsync` returns a plain `Task`. **A
handler must throw when `ExecuteAsync` returns a failure**; ignoring it would mark a rolled-back message
`processed`. #191 proves it with a test handler:
`A_failed_transaction_result_makes_the_handler_throw_and_the_message_stays_pending`.
Each real consumer (#194, #195, #198, #213) needs the same test for its own handler.

### 6. The dispatcher: lease, batch and timing (Q9, Q10)

One hosted service per producer module, on that module's table.

1. **Claim** (short transaction through the module's execution strategy):

   ```sql
   WITH due AS MATERIALIZED (
       SELECT id FROM <schema>.outbox_messages
       WHERE status = 'pending' AND next_attempt_at <= @now AND type = ANY(@types_with_a_consumer)
       ORDER BY next_attempt_at, id LIMIT @batch_size
       FOR UPDATE SKIP LOCKED)
   UPDATE <schema>.outbox_messages AS m SET next_attempt_at = @lease_end
   FROM due WHERE m.id = due.id RETURNING m.*
   ```

   The materialized CTE keeps the limit; `WHERE id IN (SELECT ... LIMIT ...)` can claim more under some plans.
   `@lease_end` (`now` + 60 s) is the lease and the **claim token** (microsecond precision, as `timestamptz`
   stores it).
2. **Deliver**, outside any dispatcher transaction, one message at a time. Each consumer gets its own DI scope.
   One 10 s timeout (`DeliveryTimeout`) covers all consumers of a message.
3. **Mark**, in a short transaction per message, only `WHERE id = @id AND next_attempt_at = @token`, writing
   values computed before the transaction (`attempts` as a number, not `+ 1`). A terminal mark (`processed` or
   `dead`) leaves `next_attempt_at` as the token and also requires `status IN ('pending', @new_status)`. So a
   rerun after an unknown commit matches its own write, and the `dead` log and counter are not skipped. A
   retry mark moves `next_attempt_at` and requires `status = 'pending'` (if the new due time equals the token, as on a
   frozen test clock, a rerun rewrites the same values). No row updated means the lease was
   lost, or a retry mark had already committed.
4. Do not start a message with less than `DeliveryTimeout + LeaseMargin` of lease left (`LeaseMargin` is a
   constant 5 s). **Release** the unstarted rows with `SET next_attempt_at = @now WHERE id = ANY(@ids) AND
   status = 'pending' AND next_attempt_at = @token`; a row that no longer matches belongs to someone else and is
   left alone. A full batch is followed at once by the next claim; otherwise wait 1 s.

**Time.** Claim, lease, backoff, `processed_at` and cleanup take `now` from `TimeProvider`, passed as a
parameter, never SQL `now()`. The clock difference between instances must be much smaller than the lease: an
instance that runs ahead can reclaim a live lease.

**Shutdown and errors.** When the host stops, no attempt is recorded: a finished delivery is still marked, and
the other claimed rows, including the one in flight, are released (token guarded, with a new short-lived
cancellation token, since the stopping token is already cancelled). Only the delivery timeout turns a
cancellation into a failure. A database error in the loop is logged and the loop continues after the poll
interval.

Why a lease and not row locks held during delivery:

- The dispatcher's transaction runs under the retrying strategy (ADR 0011), which may run the **whole
  delegate again**. With consumers inside it, one transient error on the dispatcher's connection would call
  all consumers of the batch again.
- Each consumer opens its own connection. A long dispatcher transaction would pin a second pooled connection
  per delivery, hold back vacuum, and keep 20 rows locked behind one slow consumer. A wait that crosses two
  connections through the application is also invisible to PostgreSQL's deadlock detector.
- With one commit at the end of a batch, one lost commit loses the marks of all 20 messages.

What can go wrong, and why it is safe. **Delivery is at least once, never exactly once.**

| Event | Result |
|-------|--------|
| Crash after the claim | The rows become due again when the lease ends |
| Crash after a consumer committed, before the mark | Redelivered; the inbox skips that consumer |
| Claim commit result unknown | The rerun does not see the leased rows; they wait one lease. Nothing is lost |
| Mark commit result unknown | Terminal mark: the rerun rewrites the same values. Retry mark: it matches no row. No double count. A crash between the commit and the log still loses that log and counter |
| A consumer ignores cancellation past the lease | Another instance may run it at the same time; the inbox primary key lets only one commit |

Two dispatchers do not deliver the same message twice while each delivery ends within its lease, which is the
case #190 tests.

Configuration, per module, section `<Module>:Outbox` (for example `Booking:Outbox`): `Enabled` (default true),
`PollInterval`, `BatchSize`, `LeaseDuration`, `DeliveryTimeout`, validated at startup, including
`LeaseDuration > DeliveryTimeout + LeaseMargin` (keep real headroom: near equality no message ever starts). As with
`Booking:ExpiryJob`, a disabled dispatcher logs one line and stops. Tests disable it and call `RunOnceAsync`.

### 7. Failures, dead letters and missing consumers (Q11, Q12)

- `attempts` counts **failed deliveries** and is written when a failure is recorded.

| Failed attempt | 1 | 2 | 3 | 4 | 5 | 6 |
|----------------|---|---|---|---|---|---|
| Then | wait 1 min | wait 5 min | wait 15 min | wait 1 h | wait 6 h | `dead` |

- That is about 7 h 21 min from the first failure to `dead`. A crash records no attempt, so a message that
  kills the process is retried after each lease without limit; in-process exceptions are always caught.
- **Several consumers.** All are called even if one fails. If any fails, the whole message is retried and the
  ones that succeeded are skipped by their inbox. `attempts`, `status` and `last_error` belong to the message;
  `last_error` holds the first failure.
- **Payload that cannot be read:** a failure like any other, ending in `dead`.
- **No registered consumer, or an unknown type name** (for example a row from a newer version): not claimed. It
  stays `pending`, `attempts` unchanged, and shows in `outbox_pending`. It is delivered once a consumer exists.
- This covers only the **first** consumer of a type. A second consumer added later does not receive messages
  already `processed`.
- **Replay** of a dead message, by a human, after the cause is fixed:
  `UPDATE <schema>.outbox_messages SET status = 'pending', attempts = 0, next_attempt_at = occurred_at,
  last_error = NULL WHERE id = '<id>' AND status = 'dead';`
  `occurred_at` is in the past, so the row is due at once and the database clock is not used. Consumers that had
  succeeded skip it while their inbox row exists. Every consumer must also be harmless when
  repeated (confirm, refund, unique email, role grant), because inbox rows are cleaned up (section 10).

### 8. Deposit timeliness with an asynchronous confirm

The rules do not change: `Reservation.Confirm` accepts `paidAt <= expires_at`. But the expiry job and the
inline expiry (`ExpireOverduePendingAsync`) expire any overdue `pending` booking, paid or not, and `expired` is
final (ADR 0017). Today only a late webhook meets this. With the outbox, **an on-time payment whose delivery is
delayed past the expiry of its booking is refunded, not confirmed.** Normally the delay is about a second. A
payment made in the last minute is at risk after one failed delivery, and a long outage turns on-time payments
into refunds. No slot is double booked.

The refund is itself a message. While `PaymentConfirmed`, `DepositRefundRequested` or `BookingCancelled` is `dead` (or waiting for
a consumer), the money **is** unaccounted: the charge stays `paid` although the booking is not `confirmed`,
until someone replays it.

This **narrows** the spec ("stopping the app right after the payment is saved still leads to a confirmed
booking and an email after a restart") and #194's "A restart after the payment still gives a confirmed
booking". Both hold only if the message is delivered before `expires_at`. If the downtime passes it, the
booking expires (the job runs as soon as the app starts) and the result is a refund and no email. **Proposed**
(open question 4).

### 9. The flow, and what changes in ADR 0017 (Q13)

- **Webhook (#193).** One Payments transaction: lock the charge, record the event, set the charge `paid`,
  enqueue `PaymentConfirmed`, set `processed_at`. No call to Booking. A settled charge enqueues nothing;
  `amount_mismatch` is unchanged. `paid` now means "money received", before Booking has decided.
  `ConfirmPaidAsync` and `ConfirmPaidResult` are removed; `GetDepositInfoAsync` stays.
- **Booking consumer (#194).** Lock the booking and apply the rules of ADR 0017 section 3. A transition to
  `confirmed` enqueues `BookingConfirmed`. `TooLate` (which also expires it) and `NotPending` enqueue
  `DepositRefundRequested`. An already `confirmed` booking enqueues nothing.
- **Refunds (#195).** Payments marks a `paid` charge `refunded` on `DepositRefundRequested` and on
  `BookingCancelled` (D4). Any other charge, or none (free service), is success with no change, so both
  messages for one booking refund once. A cancel that precedes the payment is covered: `PaymentConfirmed` then
  finds a cancelled booking and requests the refund.
- **ADR 0017, amended:** section 2 (`paid` no longer depends on the booking's answer; refunds are a second
  transition from `paid`), sections 3 to 5 (the synchronous confirm and its order), and the invariant "never
  `paid` and `expired`", which now holds only **after** the messages are delivered, and not while one of them
  is `dead`. Race tests must dispatch before asserting it. A client may read `pending` for a moment after the
  webhook answered 200.

### 10. Persistence, metrics, cleanup and logs (Q15)

**`<schema>.outbox_messages`**

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | `pk_outbox_messages`; the `messageId` |
| `type` | `varchar(100) not null` | the stable type name |
| `payload` | `jsonb not null` | |
| `occurred_at` | `timestamptz not null` | |
| `attempts` | `integer not null` | starts at 0 |
| `next_attempt_at` | `timestamptz not null` | due time, and the lease |
| `processed_at` | `timestamptz null` | |
| `status` | `text not null` | `ck_outbox_messages_status`: `pending`, `processed`, `dead` |
| `last_error` | `varchar(500) null` | exception type name, plus the SqlState if there is one. **Never the message** |

Index: `ix_outbox_messages_due ON (next_attempt_at) WHERE status = 'pending'`.

**`<schema>.inbox_messages`:** `message_id uuid`, `consumer varchar(100)`, `processed_at timestamptz`, all not
null; `pk_inbox_messages (message_id, consumer)`.

Outbox tables: `booking`, `payments` (#189), `catalog` (#211). Inbox tables: **#191** adds `booking` and
`payments` (migration `AddInboxMessages`), so it can prove the inbox without real consumers; #198 adds
`notifications`; #213 adds `identity`.

**Metrics.** The shared code takes the module name and creates instruments on that module's existing meter
`Slotify.<Module>` through `IMeterFactory`. Tags are closed sets, never ids.

| Instrument | Kind and unit | Tags | Meaning |
|------------|---------------|------|---------|
| `slotify.<module>.outbox_pending` | observable gauge, `{message}` | none | all `pending` rows, counted during the dispatcher's poll and cached; never a query per scrape. Instances report the same total: use max, not sum |
| `slotify.<module>.outbox_dispatched` | counter, `{message}` | `type` | marked `processed` |
| `slotify.<module>.outbox_dead` | counter, `{message}` | `type` | marked `dead` |
| `slotify.<module>.inbox_duplicates_skipped` | counter, `{message}` | `consumer` | deliveries the inbox skipped |
| `slotify.booking.payment_confirmations` | counter, `{message}` | `outcome`: `confirmed`, `already_confirmed`, `too_late`, `not_pending` | #194 |
| `slotify.payments.refunds_simulated` | existing counter | `reason`: `too_late`, `not_pending`, `booking_cancelled` | #195, once per real transition |
| `slotify.identity.professional_role_grants` | counter, `{grant}` | `outcome`: `granted`, `already_granted` | #213 |
| `slotify.catalog.professionals_linked` | counter, `{professional}` | none | #211, once per new link |
| `slotify.notifications.emails_scheduled` | counter, `{email}` | `kind`: `confirmation`, `reminder` | #198; #199 reuses it |

`Slotify.Notifications` is added to `AddMeter` by the first task that records on it. In
`slotify.payments.webhooks_received` (#193) the outcomes `confirmed`, `already_confirmed`, `refunded_too_late`
and `refunded_not_pending` are replaced by `paid`.

**Cleanup [choice].** `processed` outbox rows and inbox rows older than 30 days are deleted. Each module adds
an `ICleanupTask` (as `IdempotencyKeyCleanupTask`) that calls the shared delete, so the shared project does not
reference ServiceDefaults. `dead` and `pending` rows are never deleted.

**Logs.** Ids only. A failed attempt logs a warning with message id, consumer name, attempt number and
exception type. `dead` logs an error with the message id only. The dispatcher never passes the exception object
or the payload to the logger.

## Alternatives considered

- **A library (for example MassTransit or Wolverine).** Rejected by D6.
- **No new project; each module duplicates outbox, inbox and dispatcher.** Fits the old rules, but means 3
  dispatchers and 4 inboxes that drift apart. Rejected by the human.
- **One shared project.** Application would see EF Core through it. Rejected.
- **One shared outbox table or `DbContext`.** Breaks schema ownership (ADR 0003).
- **Row locks held while consumers run**, small batches. Simpler, and needs no lease timing. Rejected for the
  reasons in section 6.
- **Event records with no reference at all** (the registry takes accessor delegates). Keeps Contracts free of
  project references, but `Enqueue` and handlers lose the compile-time constraint. Rejected.
- **CLR type names on the wire.** A rename would strand stored rows.
- **MediatR notifications as the bus.** Rejected in ADR 0002.
- **Mark a message with no consumer as processed.** Loses events, for example payments between #193 and #194.
- **A status per consumer in the outbox.** More precise, but the producer's table would track consumers, and
  the inbox already makes a repeated call harmless.

## Consequences

- A payment is not lost if the app stops right after it: the booking is confirmed if delivery happens before
  `expires_at`, and refunded otherwise (section 8).
- The shared projects are a coupling point: a change in them affects every producer and consumer.
- Every consumer must be idempotent and tolerate any order.
- A stuck or dead message needs a human. There is no replay endpoint and no alert yet.

## Order of work

1. **#189** creates both projects, rules 1 to 7 and the `booking` and `payments` outbox. #192 (records) needs
   the abstractions project: **add the dependency on #189 to issue #192** (it lists only #188).
2. #190 (dispatcher), then #191 (inbox, with its `booking` and `payments` tables).
3. **#194 before #193**: the consumer exists before the webhook stops calling Booking (open question 3).
4. #195 and #196, then #198, #199, #211, #213. `BookingCancelled` has two consumers (#195, #199): the one that
   ships second does not receive earlier messages (section 7). Acceptable only before the first release.

## Open questions for the human

1. **ADR 0001** also says "no new projects"; the task names only 0002 to 0004. Recommendation: amend 0001 too,
   as section 1 does.
2. **Contracts reference the abstractions project** (rule 7 relaxes an existing assertion that
   `Booking.Contracts` references nothing). Recommendation: accept.
3. **#193 and #194 order.** #193 depends on nothing from #194 but removes the direct call; #194 lists #193 as a
   dependency. If #193 ships alone, payments wait as `pending` and their bookings expire. Recommendation: #194
   first (tests enqueue `PaymentConfirmed` directly), and move its "restart after the payment" criterion to
   #193. Alternative: one release for both.
4. **Late delivery of an on-time payment** (section 8). Recommendation: accept the refund. Alternative: the
   expiry job waits a grace period after `expires_at`, which delays freeing every unpaid slot.
5. **Which event refunds a cancelled paid booking.** #195 says cancelling writes `DepositRefundRequested`;
   ADR 0017 says Payments reacts to `BookingCancelled`, and #196 requires exactly one message per change.
   Recommendation: `BookingCancelled` (section 9); change the text of #195 and make it depend on #196. #195
   also names a metric `slotify.payments.refunds`; recommendation: keep `refunds_simulated`.
6. **A reschedule that overtakes the confirmation.** #198 ignores an older `version`, so a `BookingConfirmed`
   arriving after `BookingRescheduled` would send no confirmation. Recommendation: the version rule governs the
   booking's time and the reminder; the confirmation is still saved, with the latest known time, unless the
   booking is known to be cancelled. #198 then needs `starts_at` stored with the version (the email also needs
   it at send time).
7. **Free bookings** are created `confirmed` and no listed task emits `BookingConfirmed` for them, so they get
   no email. Recommendation: `CreateBooking` enqueues it in the same transaction, added to #194 or a new task.
8. **Retention of 30 days** and the cleanup tasks: no issue covers them. Recommendation: confirm, and create
   one task.
9. **Numbering.** 0018 is provisional.
10. **Two new contract reads** for the email sender (Q16). Recommendation: accept, and add them to #200.
