# 0017. Payments: the Pix deposit, the signed webhook and the expiry of unpaid bookings

- Status: Proposed (draft, needs human approval in PR review)
- Date: 2026-12-25
- Related: issue #174 (needs-design); spec `docs/specs/001-project.md` step 9 (Pix deposit). Feeds #175, #176,
  #177 and #178, and the Payments tasks that follow them (section 14). Step 10 (outbox) replaces one call
  described here (section 3)
- Builds on: ADR 0001 (error codes), 0003 (schema per module), 0004 (error mapping), 0006 (roles, the secret
  parameter pattern, the `unauthorized` category), 0007 (request limits and the client address), 0011 and 0012
  (transactions port), 0016 (the `Reservation` aggregate, states, locks, error categories, metrics naming)
- Number: **0017 is provisional.** It is the next free number at the time of writing; numbers are assigned at
  merge time, so the file may be renamed if another ADR lands first
- Human approval: **Approved by: [pending human review]. Date: [pending]**. The decisions below marked
  **[confirmed]** were taken by the human on 2026-12-23 (D3, D4, the webhook limit and the body limit, the secret
  through `AddParameter` with fail-fast startup, the dev route under `/v1/payments/dev/`). The architect's
  review of the same day fixed the contract operations, the webhook order, the routes and the place of the
  expiry job. Items marked **[choice]** were picked by the author and need an explicit answer; the rest
  follows the spec

## Decisions taken

All rows are proposals until the approval line above is filled.

| # | Question | Decision |
|---|----------|----------|
| Q1 | D3: the deposit amount **[confirmed]** | `(priceInCents * 30 + 99) / 100`, integer division in 64-bit arithmetic: 30% of the price, **rounded up to the cent**. R$ 50.01 (5001) gives 1501. A service with price 0 needs **no deposit**: its booking is created `confirmed` and no charge exists (section 1) |
| Q2 | D4: refunds **[confirmed]** | A **full simulated refund**, never partial and with no fee. "Simulated" means the charge status becomes `refunded` and a metric and a log line are written; no provider is called. Two cases are in this ADR: a payment that arrives too late or for a booking that is no longer pending (section 5). The refund after a valid cancellation of a paid booking is **decided here and built in step 10** (spec: "Refunds for cancelled bookings also wait for step 10") |
| Q3 | Booking and charge states | The booking table is the one of the spec and ADR 0016 section 2; this ADR adds nothing to it. The charge has four statuses, `pending`, `paid`, `amount_mismatch`, `refunded`, with the transitions of section 2 |
| Q4 | Routes | `POST /v1/payments/bookings/{bookingId}/deposit` (role `client`), `POST /v1/payments/webhooks/pix` (anonymous, signed), and `POST /v1/payments/dev/pix/{txid}/pay` (Development only). The spec's routes had no `/v1/payments` prefix; the `/v1` rule and the module prefix of ADR 0015 Q13 apply **[confirmed]** for the dev route, the same prefix for the other two follows (section 8) |
| Q5 | Payments to Booking contract | Two operations in `Slotify.Booking.Contracts`: `GetDepositInfoAsync(bookingId, clientId)` and `ConfirmPaidAsync(bookingId, paidAt)`, with the result enums of section 3. Booking takes the row lock; confirm is idempotent. Feeds #178 |
| Q6 | Webhook processing order | 1. body size limit, 2. signature and timestamp check before any parsing or database access, 3. Booking confirm in **its own** transaction, 4. Payments transaction: the charge state and `webhook_events.processed_at` together. A crash between 3 and 4 is repaired by the provider's retry, because confirm is idempotent (section 4) |
| Q7 | Signature scheme | Headers `X-Timestamp` (Unix seconds) and `X-Signature` (lower-case hex of HMAC-SHA256 over `timestamp + "." + rawBody`). Constant-time compare. Timestamps more than 5 minutes from `TimeProvider` are rejected. Every failure is the same 401 (section 4) |
| Q8 | Body limit **[confirmed]** | **16 KB** on the webhook, through the existing `RequestBodyLimit.Metadata`. Over the limit is 413 before the signature is checked (section 7) |
| Q9 | Webhook rate limit **[confirmed]** | Its own fixed-window policy `pix-webhook`, **300 requests per minute per client address**, configurable under `RateLimiting:PixWebhook`. The two existing policies are untouched (section 7) |
| Q10 | The signing secret **[confirmed]** | AppHost: `builder.AddParameter("pix-webhook-secret", secret: true)`, **no default and no generated value**; the value lives in the AppHost user secrets. It reaches the Api as `Payments__Webhook__SigningSecret`, i.e. the key `Payments:Webhook:SigningSecret`: at least 32 bytes of UTF-8, validated at startup in every environment, never printed. The app **refuses to start** if it is missing or short (section 6) |
| Q11 | Dev route **[confirmed]** | `/v1/payments/dev/pix/{txid}/pay` is **mapped only when the environment is Development** (the `MapPost` call is not executed otherwise; it is not just hidden from OpenAPI). It sends a real signed webhook to the webhook route (section 9) |
| Q12 | Persistence | `payments.charges` and `payments.webhook_events` as in the spec, with the names and constraints of section 10. The transaction shape is ADR 0011: Payments' **own** `IPaymentsTransactions` and `IPaymentsUnitOfWork`, retry 3 times at most 1 s apart in `UsePaymentsNpgsql`, and `DisableRetry = true` on the Aspire side (section 11) |
| Q13 | Expiry job | A `BackgroundService` in `Booking.Infrastructure`, every 30 seconds, one conditional `UPDATE` (section 12). The webhook and the job meet at the booking row lock, so only one wins |
| Q14 | Error categories | ADR 0004 and ADR 0016: 409 `payments.conflict.booking_not_active` for a deposit on a booking that is not `pending`; 404 for an unknown booking, another client's booking and an unknown `txid`; 401 `payments.unauthorized.invalid_signature` (category `unauthorized`, ADR 0006); 400 for malformed input. No 422 exists in this module (section 13) |
| Q15 | Metrics | Meter `Slotify.Payments` (new) and two counters on `Slotify.Booking` (section 15) |
| Q16 | Amount mismatch | The event is recorded, the charge becomes `amount_mismatch`, the booking is **not** confirmed, the answer is 200 (spec). `amount_mismatch` is not final: a later event with the right amount is processed normally **[choice]** |
| Q17 | Where the Pix data is generated | `txid` and `pixCode` are generated by Payments (a simulated provider lives inside the module). `txid` is 32 lower-case hex characters; `pixCode` is an opaque simulated string, not EMV-conformant **[choice]** |

## Context

- Spec step 9: a priced booking is created `pending` with `expires_at = now + 15 min`; it becomes `confirmed`
  when the deposit is paid and `expired` when 15 minutes pass. A free service is created `confirmed`. The
  spec's decisions D3 (30%, rounded up, free needs no deposit) and D4 (full simulated refund) are inputs.
- ADR 0016 already defines `pending` and `expired` in the booking status vocabulary (`ck_bookings_status`),
  the booking row lock (`FOR NO KEY UPDATE`), the `version` column, the 422/409 rule (business rule against
  state) and the meter style. #175 adds `expires_at` and the transitions; this ADR does not change that table.
- The Payments module exists only as a skeleton: `PaymentsModule` (`AddPaymentsModule`, migrate), an empty
  `PaymentsDbContext` in schema `payments` with an `InitialCreate` migration, and empty `Application`,
  `Domain` and `Contracts` projects. `Slotify.Booking.Contracts` has no operations yet. Neither module may
  read the other's tables (ADR 0003), so everything Payments needs from a booking goes through a contract.
- The Api has two rate-limit policies (`register`, `sign-in`, ADR 0007) keyed by the client address of
  `ClientKey`, a per-endpoint body limit (`RequestBodyLimit.Metadata`, answered as 413) and a startup-validated
  `RateLimitingOptions`. The AppHost already passes a generated JWT key as an environment variable
  (`Identity__Jwt__SigningKey`).
- The provider is simulated, but the webhook must behave as a real one would: signed, retried, duplicated and
  late. The spec's "done when" list is mostly about that: 10 identical webhooks confirm once, the webhook and
  the expiry job racing never leave a paid and expired booking without a refund, a changed body returns 401.

## Decision

### 1. The deposit (Q1, Q2, Q17)

- `DepositCalculator.For(priceInCents)` in `Slotify.Payments.Domain`: `((long)price * 30 + 99) / 100`
  converted back to `int`. Examples: 5001 gives 1501; 100 gives 30; 1 gives 1; 0 gives 0. No floating point.
  It is the only place the percentage lives; the 30 is a constant of the domain, not configuration.
- A price of 0 never reaches Payments in a normal flow: Booking creates that booking `confirmed` (#176) and a
  deposit request on a `confirmed` booking is 409 `booking_not_active`. The calculator still returns 0 and the
  charge constraint `ck_charges_amount` (`> 0`) makes a zero charge impossible, so a bug cannot create one.
- The deposit is a **charge** of the whole deposit amount. The rest of the price is paid at the business and is
  out of scope.
- Refund (D4): the amount refunded is the amount of the charge, in full. No fee, no partial refund, and no
  distinction between a client and an owner cancelling (cancellation fees are out of scope of the spec).
  Today's refunds (too late payment, payment for a booking that is no longer pending) are in section 5.
  The refund after the cancellation of a `confirmed` booking is added in step 10: Booking publishes
  `BookingCancelled`, Payments marks the `paid` charge `refunded`. Until then a paid, cancelled booking keeps a
  `paid` charge; this is the known gap the spec accepts.

### 2. State machines (Q3)

**Booking** (the spec's table; ADR 0016 section 2 owns it, #175 and #176 implement it):

| From | Event | To | Where |
|------|-------|----|-------|
| (new) | the service has a price | `pending`, `expires_at = now + 15 min` | #176 |
| (new) | the service is free | `confirmed` | #176 |
| `pending` | deposit paid, `paidAt <= expires_at` | `confirmed` | `ConfirmPaidAsync` |
| `pending` | 15 minutes pass | `expired` | expiry job and the same-transaction expiry of #177 |
| `pending` | client or owner cancels | `cancelled` (the 2-hour rule does not apply) | #175 |
| `confirmed` | cancelled under step 8 | `cancelled` | ADR 0016 |

`expired` and `cancelled` are final; only `confirmed` can be rescheduled.

**Charge** (`payments.charges.status`, lower-case `text`, `ck_charges_status`):

| From | Event | To |
|------|-------|----|
| (new) | deposit requested for a `pending` booking | `pending` |
| `pending` | valid event, amount equal, confirm result `Confirmed` or `AlreadyConfirmed` | `paid` |
| `pending` | valid event, amount equal, confirm result `TooLate` or `NotPending` | `refunded` (simulated) |
| `pending` | valid event, amount different | `amount_mismatch` |
| `amount_mismatch` | a later valid event with the right amount | `paid` or `refunded`, as the two rows above |
| `paid` | a booking cancellation (step 10) | `refunded` |
| `paid`, `refunded` | any further event for the charge | unchanged (the event is recorded as processed) |

- `refunded` is final. `paid` is final until step 10 adds its one transition. A charge is never deleted.
- The charge of a booking that expires unpaid stays `pending`. It is not refunded (nothing was paid) and it
  never becomes `paid`: if money still arrives, the event leads to `refunded`.
- Whether a charge may be refunded is decided by the booking's answer, never by the charge's own clock:
  `expires_at` on the charge is a copy for the response of the deposit route, not a rule.

### 3. The Payments to Booking contract (Q5)

Added to `Slotify.Booking.Contracts` by #178, in the style of ADR 0015's contracts (a status enum plus a
payload record, no exceptions for expected outcomes). The interface name is **`IBookingDepositContract`**
(proposed; #178 may refine the name, not the operations). It is the **complete list** of what Payments needs
from Booking in step 9:

| # | Operation | Returns | Meaning |
|---|-----------|---------|---------|
| 1 | `GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken)` | `NotFound`, or `Found` with `{ int PriceInCents, DepositBookingStatus Status, DateTimeOffset? ExpiresAt }` | `NotFound` when the booking does not exist **and** when it belongs to another client (existence stays hidden, as ADR 0016 section 4). `Status` is `Pending`, `Confirmed`, `Cancelled` or `Expired`; `ExpiresAt` is set only for `Pending`. A plain read with no lock |
| 2 | `ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken)` | `Confirmed`, `AlreadyConfirmed`, `TooLate`, `NotPending` | See the rules below |

Rules of `ConfirmPaidAsync`, all inside one Booking transaction through `IBookingTransactions` (ADR 0016
section 6), with `GetForUpdateAsync` (`FOR NO KEY UPDATE`) as the first statement:

1. `confirmed`: `AlreadyConfirmed`. Nothing is written, `version` is kept. This is what makes a repeated or
   half-finished webhook safe.
2. `pending` and `paidAt <= expires_at`: set `confirmed`, `version + 1`, return `Confirmed`. This holds even if
   the webhook arrives after `expires_at` and before the expiry job ran (spec: "even if the webhook arrives a
   little late"). `paidAt` is the provider's instant from the signed body, **not** the clock of the server.
3. `pending` and `paidAt > expires_at`: set `expired` in the same transaction (the same transition as the job,
   `version + 1`), return `TooLate`. The booking is never brought back.
4. `cancelled` or `expired`: `NotPending`, nothing written.
5. A missing booking is a bug (a charge cannot exist without it, and nothing deletes bookings): it is not an
   enum value; it throws and becomes 500.

- `verifySucceeded` is `null` (ADR 0016 Q15): a rerun after an unknown commit sees `confirmed` and answers
  `AlreadyConfirmed`. Payments treats `Confirmed` and `AlreadyConfirmed` the same, so the difference only
  reaches Booking's metric.
- Payments maps `TooLate` and `NotPending` to the refund path and never reads the booking again.
- The contract carries **no** price and no client for `ConfirmPaidAsync`. The amount check is Payments' (the
  charge stores the amount it asked for); Booking only knows the lifecycle.
- **Synchronous for now (spec step 9, "For now").** Step 10 replaces operation 2 with the integration event
  `PaymentConfirmed` through the Payments outbox, and Booking confirms on receiving it and answers with
  `BookingConfirmed`; the rules above then move into that consumer unchanged, and `TooLate` and `NotPending`
  become the "payment came too late, do not confirm" branch of the spec. Operation 1 stays a synchronous read.
- Architecture tests (existing) keep Payments from referencing anything of Booking except
  `Slotify.Booking.Contracts`.

### 4. The webhook (Q6, Q7)

Route `POST /v1/payments/webhooks/pix`, anonymous, body `{ eventId, txid, amountInCents, paidAt }`.

**Order of work.** Each step runs only if the previous one passed:

1. **Rate limit and body size.** The `pix-webhook` policy runs first (it counts every request, as in ADR 0007
   section 3), then the body limit of 16 KB (section 7). Over the limit is 413 with no signature work.
2. **Signature and timestamp, before any parsing or database access.** Read the raw body bytes once (at most
   16 KB). Take exactly one `X-Timestamp` and one `X-Signature` header value. The timestamp is an integer
   count of Unix seconds; it must be within **5 minutes** of `TimeProvider.GetUtcNow()` in both directions.
   The signature is the lower-case hex of `HMAC-SHA256(secret, timestamp + "." + rawBody)` with the timestamp
   as the exact header text and the body as the exact received bytes (UTF-8, no re-serialization). The
   signature is decoded to bytes and compared with `CryptographicOperations.FixedTimeEquals`. A missing,
   repeated, malformed, stale or wrong header or signature is **the same answer**: 401
   `payments.unauthorized.invalid_signature`, with a fixed `detail`, so a caller cannot tell which check
   failed. Nothing is parsed, logged from the body, or written. (The metric records a closed `reason`,
   section 15.)
3. **Parse and validate**, then **Booking confirm in its own transaction.** Parsing: `eventId` is 1 to 100
   visible ASCII characters (as ADR 0016 Q10), `txid` is 1 to 35 letters or digits, `amountInCents` is an
   integer `> 0`, `paidAt` is an ISO 8601 instant with an offset. Anything else is 400
   `payments.validation.invalid_request` (the signature was valid, so the provider has a bug and the
   retry will not help). Then, with one read of the charge by `txid` (404 `payments.not_found.charge`), the
   amount check: a different `amountInCents` skips the confirm and goes straight to step 4 as `amount_mismatch`.
   Otherwise `IBookingDepositContract.ConfirmPaidAsync(charge.BookingId, paidAt)` runs and commits in Booking.
4. **Payments transaction**, through `IPaymentsTransactions`, in this order: lock the charge row
   (`FOR NO KEY UPDATE`), `INSERT INTO payments.webhook_events ... ON CONFLICT (event_id) DO NOTHING`, and if the
   row has `processed_at` set, stop (duplicate, 200, nothing changed). Otherwise apply the charge transition of
   section 2 from the confirm result and set `webhook_events.processed_at` **in the same transaction**. The
   answer is 200.

- **Crash between 3 and 4.** Booking is `confirmed`, the charge is still `pending` and the event has no
  `processed_at`. The provider retries the same event; step 3 returns `AlreadyConfirmed`, step 4 finishes.
  "Marked as processed only after the booking is updated" (spec) is exactly this order.
- **Ten identical webhooks at once.** All ten pass 1 to 3 (the first gets `Confirmed`, the others
  `AlreadyConfirmed` under the booking row lock), then queue on the charge row lock in step 4: the first
  applies the transition and sets `processed_at`, the others see it and stop. One booking write, one charge
  write, ten answers of 200. An optional read of `webhook_events.processed_at` between steps 2 and 3 may skip
  the Booking call for events already processed; it changes no outcome and is the implementing task's choice.
- **Different `eventId`, same charge** (a provider that sends a second event for one payment): the first event
  moved the charge to `paid` or `refunded`; the second reaches step 4, finds a final charge, records its own
  event as processed and changes nothing (section 2, last row).
- Answers: 200 for everything that was understood, including `amount_mismatch`, a refund and a duplicate. 401,
  400, 404 and 413 are the only non-2xx statuses, plus 429 and 500. The provider must not retry what it
  cannot fix, which is why a valid, late payment is a **200**.
- `webhook_events.txid` is stored for the event; the body is **not** stored (it has a booking-linked amount and
  nothing else that is needed), and the signature, timestamp and secret are never logged.
- Replay protection: the timestamp window (5 minutes) plus `eventId` idempotency. A captured, valid request
  replayed inside the window has the effect of a duplicate event: none.

### 5. Late, wrong and unmatched payments

| Case | Charge | Booking | Answer |
|------|--------|---------|--------|
| Amount equal, `Confirmed` | `paid` | `confirmed` | 200 |
| Amount equal, `AlreadyConfirmed` | `paid` | unchanged | 200 |
| Amount equal, `TooLate` | `refunded` (simulated, full) | `expired` | 200 |
| Amount equal, `NotPending` | `refunded` (simulated, full) | unchanged (`cancelled` or `expired`) | 200 |
| Amount different | `amount_mismatch` | unchanged | 200 |
| Unknown `txid` | none | none | 404 `payments.not_found.charge` |

- A simulated refund writes `refunded`, increments `slotify.payments.refunds_simulated` and logs the charge id
  and the reason. It calls nothing outside the process.
- The race that the spec names: the webhook and the expiry job both reach the same booking. The job's
  `UPDATE ... WHERE status = 'pending' AND expires_at <= now` and `ConfirmPaidAsync`'s `FOR NO KEY UPDATE`
  take the same row lock, so one finishes first. If the job wins, `ConfirmPaidAsync` answers `NotPending`
  and the charge is refunded. If the confirm wins, the job's predicate re-evaluates after the lock is released
  (`READ COMMITTED`), no longer matches, and updates nothing. **There is no state where the money is `paid` and
  the booking is `expired`.** A test races the two many times with a fake clock.

### 6. The signing secret (Q10)

- AppHost (`SlotifyApplication`): constants `PixWebhookSecretParameterName = "pix-webhook-secret"` and
  `PixWebhookSecretSetting = "Payments__Webhook__SigningSecret"`; then
  `builder.AddParameter(PixWebhookSecretParameterName, secret: true)` and
  `.WithEnvironment(PixWebhookSecretSetting, pixWebhookSecret)` on the Api, next to the JWT one.
- Unlike `jwt-signing-key` (ADR 0006 section 6: `GenerateParameterDefault`, persisted), this parameter has **no
  generated default**. The secret is shared with another party (the provider), so a value nobody chose is
  useless: the developer sets it once with `dotnet user-secrets set "Parameters:pix-webhook-secret" "<value>"`
  in the AppHost project. Without a value, Aspire does not resolve the parameter and does not start the Api.
- Api side: `PaymentsWebhookOptions`, section `Payments:Webhook`, key `SigningSecret`, bound with
  `ValidateOnStart` in **every** environment. The rule, as ADR 0006: required, no default, UTF-8 text of at least
  **32 bytes**. A missing or short value stops the application at startup with a message that **never contains
  the value** (it says the key name and the minimum length only). Running the Api without the AppHost uses the
  Api's own user secrets under the same key.
- The secret is read through `IOptions`, held as bytes in a singleton `PixWebhookSigner` (one class that signs
  for the dev route and verifies for the webhook, so the format cannot drift between them), and is never
  logged, traced, returned in an error, or written to OpenAPI. Rotating it means changing the value and
  restarting; there is no overlap window for two secrets in this step (open question 6).
- Tests run with a fixed test secret of 32 or more bytes set in the test factory's configuration. A test per
  rule: missing, 31 bytes, 32 bytes.

### 7. Rate limit and body limit (Q8, Q9)

- A third policy `pix-webhook` in `RequestLimits`, built with the same `Partition` helper (fixed window, no
  queue, key from `ClientKey` which is the address handling of ADR 0007 section 2). `RateLimitingOptions` gets
  `PixWebhook` with default `PermitLimit = 300` and `Window = 1 minute`, validated by the existing validator
  (1 to 10,000 per 1 second to 24 hours) and configurable under `RateLimiting:PixWebhook`.
- Why generous: the provider sends from a few addresses, it retries and it may deliver a burst. 300 per minute
  per address is 5 per second. Too low a limit would answer a real provider with 429 and cause the retries it
  should avoid. Why still a limit: the route is anonymous, so a flood is the cheap attack; the signature check
  is the next defense and costs one HMAC.
- The rejection answer, `Retry-After` and the `rate_limited` metrics are the existing ones (`WriteRejectionAsync`).
- The route sets `.RequireRateLimiting("pix-webhook")` and `.WithMetadata(new RequestBodyLimit.Metadata(16 * 1024))`.
  The limit is 16 KB (`MaxBodyBytes = 16 * 1024`, as the other endpoints name theirs); a real body is below
  300 bytes. Too large: 413, with the existing `bad_request` code of ADR 0004 point 6, before step 2 reads it.
- The deposit route has no body and uses no new policy. A per-user limit for it is not needed (it is idempotent
  and writes one row per booking).

### 8. Routes and the HTTP contract (Q4)

All under `/v1/payments/`, kebab-case, JSON. One endpoint class per route in `Slotify.Api/Endpoints`, as Booking.

| Route | Who | Success | Errors |
|-------|-----|---------|--------|
| `POST /bookings/{bookingId}/deposit` (no body) | `client` (policy of ADR 0006) | 200 `{ txid, amountInCents, pixCode, expiresAt }`; **repeating it returns the same charge**, same `txid` and `pixCode` | 400 `invalid_request` (malformed id); 401; 403; 404 `booking`; 409 `booking_not_active` |
| `POST /webhooks/pix` body `{ eventId, txid, amountInCents, paidAt }`, headers `X-Timestamp`, `X-Signature` | the provider (signed) | 200 with an empty body | 400 `invalid_request`; 401 `invalid_signature`; 404 `charge`; 413; 429 |
| `POST /dev/pix/{txid}/pay` | anyone, Development only | 200 with the webhook's status and `eventId` | 404 `charge`; plus the webhook's errors |

- Deposit response: `amountInCents` is the deposit (D3), `expiresAt` is the booking's `expires_at` (UTC, `Z`, as ADR
  0016 Q20), `txid` and `pixCode` are strings. The route does not return the booking.
- The deposit route creates the charge only for a `pending` booking of the caller. A booking that is `confirmed`,
  `cancelled` or `expired` is 409 even if an old charge exists, so a client cannot fetch a code for a closed
  booking. A **repeat** for a `pending` booking returns the existing charge without recomputing the amount.
- **OpenAPI** (definition of done): each route has `ProducesProblem` for the statuses above. The webhook documents
  the body schema with an example, the two headers as required `header` parameters (`X-Timestamp`: integer
  Unix seconds; `X-Signature`: 64 lower-case hex characters, HMAC-SHA256 of `timestamp + "." + rawBody`), the
  5-minute tolerance, and the 16 KB and 300 per minute limits in its description. The dev route is absent from
  the document outside Development because it is not mapped.
- Error `code` values and the metric tag `error_code` follow ADR 0004 point 6: the `payments` module name
  is already one of the five allowed.

### 9. The dev route (Q11)

- `Program` maps it inside `if (app.Environment.IsDevelopment())` (the project's existing way to gate Swagger, the
  same condition). In every other environment the route does not exist: **404 from the router, no handler is
  registered, and no OpenAPI entry**. This is not an authorization check or a hidden endpoint. A test builds
  the app in `Production` and asserts 404 and that the endpoint is not in `EndpointDataSource`.
- Behaviour: read the charge by `txid` (404 if unknown), build the body
  `{ eventId = new Guid, txid, amountInCents = charge amount, paidAt = now }`, sign it with `PixWebhookSigner`
  and `TimeProvider`, and **post it over HTTP to the webhook route of the same application** (the request's
  scheme and host). This exercises the signature check, both limits and the whole pipeline the real
  provider would, which is what a demo needs. The answer is the webhook's status.
- It needs no authentication (Development only, anonymous). It is subject to the `pix-webhook` limit, because it
  goes through the real route.
- It is for demos and for the manual flow. Automated tests of the webhook sign their requests with the same
  `PixWebhookSigner` (or a test copy of the same algorithm) and do not depend on it.

### 10. Persistence (Q12)

Schema `payments`. The first Payments migration after the empty `InitialCreate`.

**`payments.charges`**

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | `pk_charges`, `Guid.CreateVersion7()` |
| `booking_id` | `uuid not null` | `ux_charges_booking_id` (unique): one charge per booking. No foreign key (ADR 0003) |
| `txid` | `varchar(35) not null` | `ux_charges_txid` (unique) |
| `pix_code` | `varchar(200) not null` | the simulated code, stored so a repeat returns the same one |
| `amount_in_cents` | `integer not null` | `ck_charges_amount`: `> 0` |
| `status` | `text not null` | `ck_charges_status`: `pending`, `paid`, `amount_mismatch`, `refunded` |
| `expires_at` | `timestamptz not null` | copy of the booking's `expires_at` when the charge is created |
| `paid_at` | `timestamptz null` | the provider's `paidAt` of the event that made the charge `paid` or `refunded` |
| `created_at` | `timestamptz not null` | `TimeProvider` |
| `version` | `integer not null` | `ck_charges_version`: `>= 1`; concurrency token, as ADR 0016 section 3 |

`ck_charges_paid`: `(status IN ('paid', 'refunded')) = (paid_at IS NOT NULL)`. A refund of an unpaid charge does
not exist: a `refunded` charge always had money arrive, so `paidAt` is known. An `amount_mismatch` charge has no
`paid_at`.

**`payments.webhook_events`**

| Column | Type | Notes |
|--------|------|-------|
| `event_id` | `varchar(100) not null` | `pk_webhook_events`; `ck_webhook_events_event_id`: visible ASCII, as ADR 0016 Q10 |
| `txid` | `varchar(35) not null` | |
| `received_at` | `timestamptz not null` | `TimeProvider` |
| `processed_at` | `timestamptz null` | set in the step 4 transaction; null means "not finished, the retry must finish it" |

- There is no foreign key between the two tables (an event may be recorded for a charge in a later step). An
  event row is written only after step 3, so an event for an unknown `txid` leaves no row.
- Retention of `webhook_events` is an open question (7); it grows by one row per delivered event.
- A drift-guard test (Testcontainers, as ADR 0016) asserts both unique indexes and the check constraints exist.

### 11. Transactions, concurrency and retries (Q12)

- `Slotify.Payments.Application` defines `IPaymentsTransactions` and `IPaymentsUnitOfWork` with exactly the shape
  of ADR 0011 section 2 and ADR 0016 section 6 (`ExecuteAsync<T>(work, verifySucceeded, ct)`, `Result` for
  `SaveChangesAsync`). `PaymentsDbContext` implements both. A shared cross-module unit of work stays rejected
  (ADR 0011): the Booking confirm and the Payments write are two transactions, on purpose (section 4).
- `UsePaymentsNpgsql` calls `EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: 1 s, errorCodesToAdd: null)`.
  `PaymentsModule` calls `EnrichNpgsqlDbContext<PaymentsDbContext>(settings => settings.DisableRetry = true)`
  (today it calls it with no override, which would let two strategies compete), exactly as the other modules.
  A test asserts `NpgsqlRetryingExecutionStrategy` with 3 and 1 s on the production registration and on the
  test factory, like the Booking test of ADR 0016.
- All rules of ADR 0011 sections 2 to 4 apply: `ChangeTracker.Clear()` at the start of each attempt, a failed
  `Result` rolls back, metrics and logs outside the delegate, no nested `ExecuteAsync`, no I/O to another
  module inside `work`. **The call to `ConfirmPaidAsync` is outside Payments' transaction**: it is step 3, before
  step 4 opens.
- `verifySucceeded` per handler:

| Handler | `T` | `verifySucceeded` | Why |
|---------|-----|-------------------|-----|
| Create deposit | the charge | `null` | A rerun finds the charge by `booking_id` (the insert is `ON CONFLICT (booking_id) DO NOTHING`, then a read) and returns it. Same `txid`, so the answer is the same |
| Process webhook (step 4) | the outcome | `null` | A rerun finds `processed_at` set and stops with 200. Metric may say `already_processed` for an event that did apply (as ADR 0011) |

- **Locks and order.** Deposit: no row lock beyond the unique index on `booking_id`, which serializes two
  concurrent requests (one inserts, the other waits for it, then reads). Webhook: Booking's row lock (inside
  Booking, released at its commit), **then** Payments' charge row lock; they are never held together, so there
  is no lock cycle between modules.
- A `DbUpdateConcurrencyException` on a charge is not translated and is a 500, as ADR 0016 section 3 (a missed
  lock is a bug). `23505` on `ux_charges_booking_id` and `ux_charges_txid` cannot occur through the insert
  because of `ON CONFLICT`; an unmapped one propagates.

### 12. Expiry (Q13)

- `ExpireOverdueBookingsService`, a `BackgroundService` in **`Booking.Infrastructure`**, with `TimeProvider` and
  the booking `DbContext`, runs every **30 seconds** and executes one conditional statement:
  `UPDATE booking.bookings SET status = 'expired', version = version + 1
  WHERE status = 'pending' AND expires_at <= @now`, through `ExecuteUpdateAsync`. It records the number of rows
  (section 15). It is safe with several instances: a second update finds no matching row.
- It does not call Payments. An expired booking with a `pending` charge needs nothing; money arriving later
  takes the refund path (section 5).
- The database constraint `ex_bookings_no_overlap` still blocks an overdue `pending` booking until the job
  runs, so (spec) **before inserting or moving a booking, overdue `pending` bookings that overlap are expired
  in the same transaction**, and the slot calculator treats them as free. That is #177 and is not changed here.
  The two mechanisms use the same predicate and the same row locks, so they cannot disagree.
- The test uses a fake `TimeProvider`: after 15 minutes plus one second another client can book the slot
  **without the job having run** (#177), and the job later finds nothing to do.

### 13. Error categories and codes (Q14)

ADR 0004 and ADR 0016 decide the categories; there is no new category. `unauthorized` (401) was added by ADR
0006. The rule of ADR 0016 section 4 applies: a request that is well formed and refused because of the **current
state** is 409; a business rule that can never succeed on retry is 422. For the deposit, "the booking is not
pending" depends on state that changes (it may be `confirmed` a second later), so it is **409**, like
`booking_not_active` in ADR 0016.

| Status | Code | When |
|--------|------|------|
| 400 | `payments.validation.invalid_request` | malformed `bookingId`; webhook body with a missing or invalid field (after a valid signature) |
| 401 | `payments.unauthorized.invalid_signature` | missing, repeated, malformed, stale (more than 5 minutes) or wrong `X-Timestamp` or `X-Signature` |
| 401, 403 | (ADR 0006 fixed codes) | the deposit route: no token, wrong role |
| 404 | `payments.not_found.booking` | the booking does not exist **or belongs to another client** (contract `NotFound`) |
| 404 | `payments.not_found.charge` | the webhook or the dev route has an unknown `txid` |
| 409 | `payments.conflict.booking_not_active` | a deposit is asked for a booking that is `confirmed`, `cancelled` or `expired` |
| 413 | `bad_request` (ADR 0004 point 6) | webhook body over 16 KB |
| 429 | `rate_limited` | over 300 requests per minute from one address |
| 500 | `unexpected` | everything else, including a missing booking in `ConfirmPaidAsync` |

- Each is a `static readonly` value in `PaymentsErrors`, identified by `ReferenceEquals` for metrics, like
  `BookingErrors`. `detail` is a fixed text per code and never contains ids, amounts or the signature.
- The spec says "404 unknown booking or `txid`", "401 bad signature or old timestamp" and "409 `booking_not_active`
  when asking for a deposit": all three are kept; the codes are named here.
- ADR 0006 section 8 sends `WWW-Authenticate: Bearer` with category `unauthorized`. For the webhook that header is
  misleading (the caller authenticates with a signature, not a token). The implementing task must make the
  header apply only to bearer failures (open question 8).

### 14. Order of work for the implementing tasks (not code in this ADR)

The race tests come first and must fail before the guard exists, as the spec and ADR 0016 section 13 say. The
Ready queue and the Payments tasks that follow:

1. **#175**: add `pending` and `expired` handling and `expires_at` to the booking (a migration for the column,
   with the check "`pending` implies `expires_at`"; `ck_bookings_status` and the transition table of ADR 0016
   are not touched), the `pending` transitions of the domain and the cancellation of a `pending` booking
   without the 2-hour rule.
2. **#176**: create bookings `pending` with `expires_at = now + 15 min` (priced) or `confirmed` (free); the
   replay stores the status.
3. **#177**: expire overdue `pending` bookings in the same transaction as insert or move, and treat them as free
   in the slot calculator; the fake-clock test "another client books after 15 minutes, job not run".
4. **#178**: `Booking.Contracts` for Payments: `IBookingDepositContract` with the two operations of section 3,
   implemented in Booking with the row lock and the rules, with a Booking-only test per result value.
5. **Payments foundation** (new task): domain (`Charge`, `DepositCalculator`, `PaymentsErrors`), the ports of
   section 11, the migration of section 10, the retry configuration and its test. Test: 5001 gives 1501.
6. **Deposit route** (new task): `POST /v1/payments/bookings/{bookingId}/deposit`, the repeat returns the same
   charge (concurrent repeats give one row), 404 for another client's booking, 409 for a non-pending one.
7. **Webhook secret and signer** (new task): AppHost parameter, `PaymentsWebhookOptions` with startup
   validation, `PixWebhookSigner`, tests for missing, short and valid secrets (section 6).
8. **Webhook route** (new task): body and rate limits, the order of section 4, the table of section 5; tests
   for 401 on a changed body, a wrong signature and an old timestamp (state unchanged), the same webhook 10
   times at once, a crash between steps 3 and 4 (fault injection), amount mismatch, late payment, and the
   webhook racing the expiry job with the invariant "never `paid` and `expired`".
9. **Expiry job** (new task, `Booking.Infrastructure`): the service of section 12 and its metric. May run in
   parallel with 5 to 7 once #175 is merged.
10. **Dev route** (new task, last): section 9, with the Production-404 test. Then the OpenAPI review of
    section 8 and the metrics check of section 15.

Steps 5 to 8 depend on #178; step 8 also needs 9 for the race test.

### 15. Metrics (Q15)

Meter `Slotify.Payments` is new and is added to `AddMeter(...)` in `Slotify.ServiceDefaults`. Counters are
recorded once per request **outside** the `work` delegate (ADR 0011 section 4). Tag values are closed sets, never
ids, amounts, `txid` or the header values.

| Counter | Tags | Values | Meter |
|---------|------|--------|-------|
| `slotify.payments.deposits_requested` | `outcome` | `created`, `existing`, `booking_not_found`, `booking_not_active`, `invalid_request` | Payments |
| `slotify.payments.webhooks_received` | `outcome` | `confirmed`, `already_confirmed`, `already_processed`, `amount_mismatch`, `refunded_too_late`, `refunded_not_pending`, `charge_not_found`, `invalid_request` | Payments |
| `slotify.payments.webhooks_rejected` | `reason` | `missing_header`, `malformed_header`, `stale_timestamp`, `bad_signature` (the HTTP answer is the same 401 for all four, section 4) | Payments |
| `slotify.payments.refunds_simulated` | `reason` | `too_late`, `not_pending` (and `booking_cancelled` added by step 10) | Payments |
| `slotify.booking.deposit_confirmations` | `outcome` | `confirmed`, `already_confirmed`, `too_late`, `not_pending` | Booking |
| `slotify.booking.bookings_expired` | none | adds the number of rows each job run updated | Booking |

- `413` and `429` are counted by the existing Api counters (`failed_results`, `rate_limited`, ADR 0004 and 0007).
- Names follow ADR 0014 and ADR 0016: plural-noun counters, one `outcome` or `reason` tag.
- Logs (structured) carry the booking id, charge id and outcome only: never the `eventId` as a tag, never the
  body, the signature, the secret, the `pixCode` or the amounts of a user.

## Alternatives considered

- **Confirm the booking and update the charge in one transaction.** Impossible without a shared unit of work
  across two schemas and modules, which ADR 0011 rejected. Two transactions plus an idempotent confirm give the
  same safety and the spec describes it ("the provider's retry repairs it").
- **Update the charge first, confirm after.** Rejected: a crash would leave the event `processed` with a
  booking that was never confirmed, and the retry would stop at the duplicate check. The spec's order (mark
  processed only after the booking is updated) is kept.
- **Insert the `webhook_events` row before calling Booking, as a lock.** Rejected: a row with `processed_at` null
  would be written for nothing on a rejected request, and the serialization is already given by the booking
  row lock and the charge row lock.
- **Parse the body, then check the signature.** Rejected: a bad body would get a 400 before the caller proves
  it knows the secret, and the parser would run on unauthenticated input. The signature is over the raw bytes
  so no parsing is needed.
- **A generated and persisted secret like the JWT key.** Rejected by the human: the secret is shared with the
  provider, so it must be chosen and not rotated by Aspire on a volume reset.
- **Put the secret in `appsettings` with a development value.** Rejected: a default value can ship; the app
  must refuse to start without a real one.
- **One global rate limit, or reusing the sign-in policy.** Rejected: the provider's volume and the
  anonymous-user volume differ by orders of magnitude, so one number would be wrong for one of them.
- **Hide the dev route behind authorization or an OpenAPI filter.** Rejected: an endpoint that exists can be
  called. Not mapping it removes the risk.
- **A dev route that calls the webhook handler in process.** Rejected for the demo: it would skip the signature
  and the limits, so it proves less than the real call.
- **Pending charge refunded when the booking expires unpaid.** Rejected: nothing was paid, so there is nothing
  to refund; marking it would hide real refunds in the metric.
- **A 422 for a deposit on a non-pending booking.** Rejected: ADR 0016 draws the line at current state, and the
  same booking may be `pending` a moment earlier. 409.
- **Return 4xx for a late or wrong-amount payment, so the provider retries.** Rejected by the spec (200) and
  by sense: a retry cannot change the outcome.
- **The expiry job in Payments or a separate module.** Rejected by the architect: the job changes Booking's
  rows, and Booking owns them (ADR 0003).
- **Compute the deposit with a decimal or a double.** Rejected: integer cents, as ADR 0009.

## Consequences

- A booking is confirmed only after a verified, in-time payment, and the money of a late payment is always
  accounted for (`refunded`). The invariant "never `paid` and `expired`" holds because both sides take the
  booking row lock.
- Payments depends on Booking's contract being synchronous, in process: an unavailable Booking database makes the
  webhook answer 500 and the provider retries. Step 10 removes that coupling for the confirm.
- A crash between steps 3 and 4 leaves a window where the booking is `confirmed` and the charge `pending`. It
  closes at the next retry of the event; a provider that never retries leaves it open. Accepted by the spec;
  a reconciliation job is not part of this step.
- A paid, cancelled booking keeps a `paid` charge until step 10 (D4's refund). Between now and then no money
  moves (it is simulated), but the data does not yet say `refunded`.
- The webhook is anonymous and public, so its safety rests on the signature, the 5-minute window, the two
  limits and a secret that is at least 32 bytes. A leaked secret lets anyone confirm any booking with a
  correct amount: the secret is as sensitive as the JWT key.
- The AppHost no longer starts the Api until the developer sets `Parameters:pix-webhook-secret`. This is
  intentional; it must appear in the README of the setup, and in the test factory configuration.
- `RateLimitingOptions`, `RequestLimits`, `SlotifyApplication`, `PaymentsModule` and `Program` each get a small
  addition; the Booking contracts project gets its first operations (#178).
- `webhook_events` grows by one row per delivered event and has no cleanup in this step (open question 7).
- The Payments module now has one more meter that must be registered in ServiceDefaults, and its error codes
  need no change to the Api mapper (the `payments` module name is already allowed).

## Open questions for the human

1. **Q16, `amount_mismatch` is not final.** A later event with the right amount is processed normally. The
   alternative: `amount_mismatch` is final and needs manual handling (simpler, but a provider that corrects the
   amount could never confirm the booking). Which one?
2. **Section 3, `TooLate` expires the booking.** `ConfirmPaidAsync` moves a `pending` booking with
   `paidAt > expires_at` to `expired` in the same transaction. The alternative is to leave that to the job (the
   booking stays `pending` for up to 30 seconds, and a second `ConfirmPaidAsync` for the same booking also gives
   `TooLate`). Confirm the first.
3. **Section 3, the interface name `IBookingDepositContract`** and the result type names are proposals for #178.
   Confirm or rename. The operations are fixed by the architect's review.
4. **Section 9, the dev route posts over HTTP** to the same application using the request's host. The alternative
   (in-process call) is simpler but skips the signature and the limits. Confirm, and say whether it may take an
   optional amount to demo `amount_mismatch`.
5. **Q17, `txid` is 32 hex characters and `pixCode` is an opaque simulated string.** Confirm, or ask for a
   shape closer to a real Pix "copia e cola" payload.
6. **Section 6, secret rotation.** A single secret, changed with a restart. Should the webhook accept two secrets
   (old and new) for a rotation window? It is not needed for a simulated provider.
7. **Section 10, `webhook_events` retention.** Keep forever, or delete rows older than N days (the provider's
   retry horizon is days, so 30 would be safe)? A cleanup service like ADR 0016 Q12 would be needed.
8. **Section 13, `WWW-Authenticate: Bearer` on the webhook 401.** ADR 0006's mapper adds it to every
   `unauthorized` error. Confirm that the implementing task changes the mapper (or the endpoint) so the webhook's 401
   has no `Bearer` challenge, and say whether that is a separate task.
9. **Section 4, webhook body fields.** The `eventId` limit (100 visible ASCII characters) and the `txid` limit (35)
   are the author's. Confirm.
10. **Section 7, the client address.** All webhook traffic from one provider address shares 300 per minute. If the
    provider sits behind a proxy, `TrustedProxies` (ADR 0007) must be configured or every caller shares one
    key. Confirm this is acceptable for the demo.
11. **Spec differences.** The spec's routes have no `/v1/payments` prefix (Q4), the signature details of
    section 4 (Unix seconds, hex) and the 16 KB and 300 per minute limits were not in the spec, and the spec
    does not say what happens to `amount_mismatch` afterwards (Q16). The decisions of the human and the
    architect are followed everywhere; nothing in the spec is contradicted.
12. **Numbering.** 0017 is provisional and is assigned at merge time.
