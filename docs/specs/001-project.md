# Slotify: specs for the 12 steps

Each spec says what to build, the rules, and how to know it is done. Finish one step with its tests before starting the next.

- **Steps 1 to 3** record what we already discussed, so use them as a checklist.
- **Steps 4 to 12** are new. Choices I made for you are marked **[choice]**.
- I wrote this without seeing your repository. If a route, error code or name differs from your code or ADRs, keep yours.

## Decide these first

| #   | Decision                                                   | My default                                                                | Affects  |
| --- | ---------------------------------------------------------- | ------------------------------------------------------------------------- | -------- |
| D1  | How often can a slot start?                                | Every 15 minutes, counted from the start of each working interval         | 5, 6, 8  |
| D2  | How far ahead can clients book?                            | 60 days                                                                   | 5, 6, 8  |
| D3  | How much is the deposit?                                   | 30% of the price, rounded up to the cent. A free service needs no deposit | 9        |
| D4  | What happens to a paid deposit after a valid cancellation? | Full (simulated) refund                                                   | 8, 9, 10 |
| D5  | Can the owner cancel inside the 2-hour limit?              | Yes, until the booking starts                                             | 8        |
| D6  | Outbox: write it or use a library?                         | Write it. It is small, and you can explain every line in an interview     | 10       |

**About the order:** step 6 needs a signed-in client. You already have tokens and the `owner` role, so add the `client` role before step 6. Step 11 then completes the rest.

## Rules for every step

- **Time:** store instants in UTC (`timestamptz`). Store working hours as local time and read them in the business time zone. Get "now" from `TimeProvider`, so tests can control it.
- **Intervals:** the start is included and the end is not. A booking that ends at 10:00 does not conflict with one that starts at 10:00.
- **Money:** integer cents in BRL.
- **Errors:** Problem Details with a stable `code`, using the categories in ADR 0004.
- **Access:** someone else's resource returns 404, so its existence stays hidden.
- **Logs:** ids only. No names, emails or tokens.
- **Modules:** a module references only another module's `Contracts` project and never reads its tables.
- **Tests:** unit tests for domain rules, and integration tests on real PostgreSQL with Testcontainers.

---

## 1. Skeleton

**Goal:** anyone can clone the repository and run the API with one command.

**Build**

- The solution, with the modules Catalog, Booking, Payments, Notifications and Identity. Each has `Domain`, `Application`, `Infrastructure` and `Contracts`.
- PostgreSQL in Docker, with one schema per module.
- `GET /health/live`: the process is running. It does not check the database.
- `GET /health/ready`: the database answers.

**Architecture tests**

- A module references another module only through `Contracts`.
- `Domain` does not reference `Infrastructure`, EF Core or ASP.NET Core.
- `Contracts` does not reference its own module's internals.

**Done when**

- [ ] One command starts the API and the database from a clean clone.
- [ ] With PostgreSQL stopped, `ready` returns 503 and `live` returns 200.
- [ ] Adding a forbidden reference on purpose makes an architecture test fail.

---

## 2. Register a business

**Goal:** an owner creates a business with a name and a time zone.

**API**

| Route                                        | Success             |
| -------------------------------------------- | ------------------- |
| `POST /businesses` with `{ name, timeZone }` | 201 with `Location` |
| `GET /businesses/{businessId}`               | 200                 |

**Rules**

- The user must already have the `owner` role, read from the token. One owner can have many businesses.
- The name is trimmed, has 1 to 100 characters and has no control characters.
- The name is unique per owner, ignoring case.
- The time zone is an IANA id such as `America/Sao_Paulo`. Windows ids and fixed offsets are rejected.

**Data:** `catalog.businesses (id, owner_id, name, time_zone, created_at)`, with a unique index on `(owner_id, lower(name))`.

**Errors:** 400 invalid name or time zone, 401 no token, 403 not an owner, 404 another owner's business, 409 `business_name_taken`.

**Done when**

- [ ] "Acme" and " ACME " conflict for one owner, but two different owners can both use "Acme".
- [ ] Two simultaneous requests with the same name give one 201 and one 409.
- [ ] `-03:00` and `E. South America Standard Time` return 400.
- [ ] The business name never appears in the logs.

---

## 3. Professionals and services

**Goal:** the owner registers who works there, what they offer, and who does what.

**API** (under `/businesses/{businessId}`)

| Route                                                                 | Success                        |
| --------------------------------------------------------------------- | ------------------------------ |
| `POST /professionals` with `{ name }`                                 | 201                            |
| `POST /services` with `{ name, durationMinutes, priceInCents }`       | 201                            |
| `GET /professionals`, `GET /services`                                 | 200, each item with `isActive` |
| `PUT /professionals/{id}`, `PUT /services/{id}` with the full body    | 200                            |
| `POST /{professionals or services}/{id}/deactivate` and `/reactivate` | 204, safe to repeat            |
| `PUT /professionals/{id}/services/{serviceId}`                        | 204, safe to repeat            |

**Rules**

- Duration: 5 to 480 minutes, in multiples of 5. Price: 0 to 10,000,000 cents (R$ 100,000).
- Service names are unique per business, ignoring case. Professional names can repeat.
- Limits per business: 50 active professionals and 100 active services. Reactivating also checks the limit.
- There is no hard delete. An inactive item keeps its assignments and can be edited.
- A new assignment with an inactive item returns 409. Repeating an existing assignment returns 204.
- A professional only gets services from the same business.

**Data**

- `catalog.professionals` and `catalog.services`, both with `business_id` and `is_active`.
- `catalog.professional_services`, with composite foreign keys that include `business_id`.
- To enforce a limit, lock the business row (`FOR UPDATE`), then count, then write.

**Errors:** 400 validation, 404 not found, 409 `service_name_taken`, `limit_reached` or `item_inactive`. When an inactive service holds the name, include its id in the 409.

**Known risk:** two tabs editing the same item means the last save wins. Record it now and add `xmin` later.

**Done when**

- [ ] Durations 0, 7 and 485 are rejected, and 5 and 480 are accepted.
- [ ] The database itself refuses an assignment across two businesses.
- [ ] With one place left, a create and a reactivate at the same time give one success and one 409.
- [ ] Two simultaneous identical assignments both return 204 and leave one row.

---

## 4. Working hours and days off

**Goal:** the owner defines when each professional works.

**API** (under `/businesses/{businessId}/professionals/{professionalId}`)

| Route                                          | Success |
| ---------------------------------------------- | ------- |
| `PUT /working-hours`, replaces the whole week  | 200     |
| `GET /working-hours`                           | 200     |
| `POST /days-off` with `{ startDate, endDate }` | 201     |
| `GET /days-off?from=&to=`                      | 200     |
| `DELETE /days-off/{id}`                        | 204     |

```json
{
  "days": [
    {
      "day": "monday",
      "intervals": [
        { "start": "09:00", "end": "12:00" },
        { "start": "13:00", "end": "18:00" }
      ]
    }
  ]
}
```

**Rules**

- Times are local to the business. A day that is missing from the list is a day without work.
- **[choice]** A day has at most 4 intervals, so a lunch break is just the gap between two of them.
- Times are multiples of 5 minutes, and `start` comes before `end`. An interval cannot cross midnight, so the latest end is 23:55.
- Intervals on the same day cannot overlap. They may touch, and the calculation joins them.
- A day off is a range of local dates, with both ends included. For one day, use the same date twice. The maximum is 366 days.
- Days off for one professional cannot overlap.
- **[choice]** Do not store a reason for the day off. It could reveal health data, which LGPD treats as sensitive.
- Changing hours or adding a day off never cancels existing bookings. The owner sees them in the booking list from step 6.

**Data**

- `catalog.working_intervals (id, professional_id, day_of_week, start_time, end_time)`.
- `catalog.days_off (id, professional_id, start_date, end_date)`, with an exclusion constraint on the date range. It is good practice for step 7.
- Replace the week in one transaction, locking the professional row first so two saves cannot mix.

**Errors:** 400 `invalid_interval` or `intervals_overlap`, 404 not found, 409 `day_off_overlap`.

**Done when**

- [ ] A week with a lunch break is saved and read back identical.
- [ ] `09:00–12:00` with `11:00–14:00` is rejected, and `09:00–12:00` with `12:00–14:00` is accepted.
- [ ] An invalid `PUT` leaves the previous week unchanged.
- [ ] Two overlapping days off sent at the same time give one 201 and one 409.

**Out of scope:** blocking only part of a day, and national holidays.

---

## 5. List available slots

**Goal:** for a service and a day, return every time a client can book.

**API:** `GET /businesses/{businessId}/services/{serviceId}/slots?date=2027-01-15&professionalId={optional}`

```json
{
  "date": "2027-01-15",
  "timeZone": "America/Sao_Paulo",
  "slots": [
    {
      "professionalId": "…",
      "startsAt": "2027-01-15T09:00:00-03:00",
      "endsAt": "2027-01-15T10:00:00-03:00"
    }
  ]
}
```

**Access:** any signed-in user. Clients also need to see what they can book, so open the service list to them, showing active items only.

**Design:** one pure function in `Booking.Domain`, with no database and no clock:

```
Calculate(date, zone, workingIntervals, daysOff, busyPeriods, duration, now) -> slots
```

The application layer loads the schedule through `Catalog.Contracts` and the busy periods from `booking`.

**Algorithm, for each active professional who does the service**

1. If the date is a day off, return nothing.
2. Take that weekday's intervals and join the ones that touch.
3. Convert each interval's start and end to instants in the business time zone. Drop it if the end is not after the start.
4. Starting at the interval start, move forward 15 minutes at a time (D1).
5. Keep a candidate if it ends by the end of the interval, starts after `now`, and overlaps no busy period.
6. Sort by start time, then by professional id.

**Rules**

- A past date, or one more than 60 days ahead (D2), returns 200 with an empty list. "Today" means today in the business time zone.
- Daylight saving: a local time that does not exist moves forward by the size of the gap. A time that happens twice uses the first one. NodaTime's `InZoneLeniently` does exactly this. Brazil has no daylight saving today, but other time zones do.

**Errors:** 400 invalid date, 404 unknown or inactive service or professional.

**Test table:** working hours are 09:00–12:00 and 13:00–18:00, unless the row says otherwise.

| Case                                            | Expected slots                           |
| ----------------------------------------------- | ---------------------------------------- |
| 60 min, no bookings                             | 26 (9 morning, 17 afternoon)             |
| 60 min, booking 10:00–11:00                     | 19 (only 09:00 and 11:00 in the morning) |
| 60 min, now is 09:20 that day                   | 24 (first is 09:30)                      |
| 240 min, no bookings                            | 5 (13:00 to 14:00)                       |
| Day off                                         | 0                                        |
| New York, 2027-03-14, hours 01:00–04:00, 60 min | 5 (01:00, 01:15, 01:30, 01:45, 03:00)    |
| New York, 2027-11-07, hours 00:00–03:00, 60 min | 13 (the day has an extra hour)           |

**Done when**

- [ ] Every row in the table is a unit test.
- [ ] Property tests with random inputs prove that no slot overlaps a busy period, leaves the working hours or starts in the past.
- [ ] A professional who does not do the service never appears.

**Out of scope:** caching. Measure in step 12 first.

---

## 6. Book a slot

**Goal:** a client reserves a time, and a taken slot returns 409.

**API**

| Route                                                                                   | Who                     | Success             |
| --------------------------------------------------------------------------------------- | ----------------------- | ------------------- |
| `POST /businesses/{businessId}/bookings` with `{ serviceId, professionalId, startsAt }` | client                  | 201 with `Location` |
| `GET /bookings/{bookingId}`                                                             | its client or the owner | 200                 |
| `GET /bookings`                                                                         | client, own bookings    | 200                 |
| `GET /businesses/{businessId}/bookings?from=&to=&professionalId=`                       | owner                   | 200                 |

**Rules**

- The client id comes from the token, never from the body.
- `startsAt` must include an offset. The server calculates the end.
- The time must be one that step 5 would offer if there were no bookings. Reuse the same function, so the two can never disagree.
- Copy the service name, duration and price into the booking. Later changes to the service do not affect it.
- The booking starts as `confirmed`. Step 9 changes that to `pending`.
- **[choice]** A client may hold bookings at the same time with different professionals.

**Data:** `booking.bookings (id, business_id, professional_id, service_id, client_id, starts_at, ends_at, service_name, duration_minutes, price_in_cents, status, version, created_at)`. `version` goes up on every change, and step 10 uses it. There are no foreign keys to `catalog`, because another module owns those tables.

**Errors**

| Status | Code                  | When                                                                        |
| ------ | --------------------- | --------------------------------------------------------------------------- |
| 400    | `slot_not_offered`    | outside working hours, off the 15-minute grid, in the past or too far ahead |
| 400    | `service_not_offered` | the professional does not do this service                                   |
| 404    |                       | business, service or professional not found                                 |
| 409    | `item_inactive`       | the service or professional is inactive                                     |
| 409    | `slot_taken`          | an active booking overlaps                                                  |

**Known gap:** checking and then inserting is not safe when two requests arrive together. Leave it for now. Write the race test and watch it fail, because that failure is the story you tell in step 7.

**Done when**

- [ ] A booked slot disappears from step 5.
- [ ] A partly overlapping booking returns 409, and one that starts exactly when another ends returns 201.
- [ ] Changing the service price does not change an existing booking.
- [ ] Another client's booking returns 404.

---

## 7. Prevent double booking

**Goal:** two active bookings for one professional can never overlap, and a repeated request never creates a second booking.

**Exclusion constraint**

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;

ALTER TABLE booking.bookings
  ADD CONSTRAINT bookings_no_overlap
  EXCLUDE USING gist (
    professional_id WITH =,
    tstzrange(starts_at, ends_at, '[)') WITH &&
  )
  WHERE (status IN ('pending', 'confirmed'));
```

- Map SQLSTATE `23P01` on this constraint to 409 `slot_taken`. Keep the check from step 6 only as a fast path.
- Simultaneous inserts can also deadlock (`40P01`). Retry the whole transaction up to 3 times. If the load test still shows many deadlocks, take a transaction advisory lock on the professional before inserting.

**Idempotency key**

- `POST` bookings requires an `Idempotency-Key` header with 1 to 100 characters. The client creates a new one for each booking attempt.
- Table: `booking.idempotency_keys (client_id, key, request_hash, response_body, created_at)`, with primary key `(client_id, key)`.

Do all of this in one `READ COMMITTED` transaction:

1. Insert the key with `ON CONFLICT DO NOTHING`. If another request is using the same key, PostgreSQL waits for it to finish.
2. If the key was inserted, create the booking, save the response and commit.
3. If it already existed with the same hash, return the saved 201 response.
4. If it already existed with a different hash, return 409 `idempotency_key_reused`.

A failed booking rolls the key back too, so the client can try again with it. Delete keys older than 24 hours.

**Errors:** 400 `idempotency_key_required`, 409 `slot_taken`, 409 `idempotency_key_reused`.

**Done when**

- [ ] 100 clients request one slot at the same time: exactly one 201, 99 responses with 409, no 500, and one row in the table.
- [ ] The same request sent 20 times at once with one key: every response is 201 with the same booking id, and there is one row.
- [ ] Requests for different but overlapping times also leave only one booking.
- [ ] Removing the constraint makes the race test fail. This proves that the test works.

**Test tip:** keep the connection pool below PostgreSQL's `max_connections` (100 by default), or you will be testing connection errors instead.

---

## 8. Cancel and reschedule

**Goal:** plans can change, within clear limits.

**API**

| Route                                                                        | Success             |
| ---------------------------------------------------------------------------- | ------------------- |
| `POST /bookings/{bookingId}/cancel`                                          | 204, safe to repeat |
| `POST /bookings/{bookingId}/reschedule` with `{ startsAt, professionalId? }` | 200                 |

**Rules**

| Who        | Cancel                         | Reschedule                             |
| ---------- | ------------------------------ | -------------------------------------- |
| Client     | until 2 hours before the start | until 2 hours before the current start |
| Owner (D5) | until the start                | until the start                        |

- Exactly 2 hours before is still allowed.
- Cancelling frees the slot immediately. The row stays, with `cancelled_at` and `cancelled_by`.
- Rescheduling keeps the same booking id, service, price and duration.
- The new time follows the rules from step 6. Ignore the booking's own current time, so it can move by 15 minutes.
- Rescheduling to the same time and professional returns 200 and changes nothing.
- Make the move with one `UPDATE`. If the new slot is taken, the client keeps the old one.
- Lock the booking row first, so a cancel and a reschedule cannot both act on old data.

**Errors:** 400 `slot_not_offered`, 404 not found, 409 `change_window_closed`, `booking_already_started`, `booking_not_active` or `slot_taken`.

**Done when**

- [ ] With a fake clock, 2h00m before is accepted and 1h59m59s is rejected.
- [ ] The owner can cancel 30 minutes before, and the client cannot.
- [ ] Rescheduling to a taken slot returns 409 and the original booking is unchanged.
- [ ] Two bookings racing to move to one free slot: one gets 200 and the other gets 409.

**Out of scope:** cancellation fees and a limit on the number of reschedules.

---

## 9. Pix deposit

**Goal:** a booking is confirmed only after its deposit is paid, and an unpaid one frees the slot after 15 minutes.

**Booking states**

| From        | Event                   | To                                           |
| ----------- | ----------------------- | -------------------------------------------- |
| (new)       | the service has a price | `pending`, with `expires_at` = now + 15 min  |
| (new)       | the service is free     | `confirmed`                                  |
| `pending`   | deposit paid            | `confirmed`                                  |
| `pending`   | 15 minutes pass         | `expired`                                    |
| `pending`   | client or owner cancels | `cancelled` (the 2-hour rule does not apply) |
| `confirmed` | cancelled under step 8  | `cancelled`                                  |

`expired` and `cancelled` are final. Only `confirmed` bookings can be rescheduled.

**API**

| Route                                                                | Who                    | Success                                                                                      |
| -------------------------------------------------------------------- | ---------------------- | -------------------------------------------------------------------------------------------- |
| `POST /bookings/{bookingId}/deposit`                                 | its client             | 200 with `{ txid, amountInCents, pixCode, expiresAt }`. Repeating it returns the same charge |
| `POST /webhooks/pix` with `{ eventId, txid, amountInCents, paidAt }` | the simulated provider | 200                                                                                          |
| `POST /dev/pix/{txid}/pay`                                           | Development only       | sends a signed webhook, for demos                                                            |

**Deposit:** `(priceInCents * 30 + 99) / 100` with integer division (D3). Payments reads the price, state and expiry through `Booking.Contracts`.

**Webhook rules**

- Header `X-Timestamp`, plus `X-Signature` = HMAC-SHA256 of `timestamp + "." + rawBody`. Compare in constant time and reject timestamps more than 5 minutes off.
- The same `eventId` can arrive many times, but it takes effect once. Mark it as processed only after the booking is updated, so a retry can finish work that failed halfway.
- Wrong amount: save it as `amount_mismatch`, do not confirm the booking, and return 200.
- If the booking is `pending` and `paidAt` is not after `expires_at`, confirm it. This holds even if the webhook arrives a little late.
- Otherwise the money came too late. Mark the payment `refunded` (simulated) and never bring the booking back.

**Expiry**

- A background job runs every 30 seconds and moves overdue `pending` bookings to `expired` with one conditional `UPDATE`.
- The database constraint still blocks an overdue booking until the job runs. So before inserting or moving a booking, expire overdue ones that overlap, in the same transaction. Step 5 should also treat them as free.
- The webhook and the job lock the same row, so only one of them wins.

**Data**

- `booking.bookings`: add `expires_at`.
- `payments.charges (id, booking_id unique, txid unique, amount_in_cents, status, expires_at, paid_at)`.
- `payments.webhook_events (event_id primary key, txid, received_at, processed_at)`.

**Errors:** 401 bad signature or old timestamp, 404 unknown booking or `txid`, 409 `booking_not_active` when asking for a deposit.

**For now:** Payments calls Booking directly through its contract. If the app stops between the two writes, the provider's retry repairs it. Step 10 replaces this call with an event. Refunds for cancelled bookings also wait for step 10.

**Done when**

- [ ] A R$ 50.01 service has a deposit of 1501 cents.
- [ ] The same webhook sent 10 times at once confirms the booking once.
- [ ] After 15 minutes on a fake clock, another client can book the slot, even if the job has not run.
- [ ] The webhook and the expiry job racing never leave a paid, expired booking without a refund.
- [ ] A changed body or a wrong signature returns 401 and changes nothing.
- [ ] `/dev/pix` does not exist outside Development.

---

## 10. Notifications with the Outbox

**Goal:** a paid booking always leads to an email, even if the app or the mail server fails in between.

**Flow**

1. The webhook saves the payment **and** a `PaymentConfirmed` message in `payments.outbox_messages`, in one transaction.
2. Booking receives it, confirms the booking and saves `BookingConfirmed` in its own outbox, also in one transaction.
3. Notifications receives `BookingConfirmed`, sends a confirmation email and schedules a reminder for 24 hours before.

Going through Booking matters: if the payment came too late, the client must not receive a confirmation.

**Events**

| Event                    | From     | Effect                                 |
| ------------------------ | -------- | -------------------------------------- |
| `PaymentConfirmed`       | Payments | Booking confirms, or asks for a refund |
| `BookingConfirmed`       | Booking  | confirmation email and reminder        |
| `BookingRescheduled`     | Booking  | moves the reminder                     |
| `BookingCancelled`       | Booking  | removes the reminder                   |
| `DepositRefundRequested` | Booking  | Payments marks the charge `refunded`   |

Every event has `messageId`, `occurredAt`, `bookingId` and, when Booking sends it, the booking `version`. Events never carry a name or an email. Notifications asks `Identity.Contracts` for the address when it sends.

**Outbox and inbox rules**

- The dispatcher reads pending rows with `FOR UPDATE SKIP LOCKED`, so two app instances can run together.
- Delivery is at least once. Each consumer saves `(message_id, consumer)` in its inbox, in the same transaction as its work, and skips repeats.
- On failure, retry after 1 min, 5 min, 15 min, 1 h and 6 h. Then mark the message `dead` and log an error with its id.
- Events can arrive out of order. Notifications keeps the latest `version` for each booking and ignores older ones.

**Reminder rules**

- If the booking starts in less than 24 hours, send only the confirmation.
- Email consumers only save the email to send. A separate worker sends it, so a slow mail server never holds an inbox transaction open.
- Show the time in the business time zone.

**Data**

- `outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, processed_at, status, last_error)` in `payments` and `booking`.
- `inbox_messages (message_id, consumer, processed_at)` in each consuming module.
- `notifications.emails (id, booking_id, kind, booking_version, due_at, status, attempts, sent_at)`, unique on `(booking_id, kind, booking_version)`.

**Local email:** run Mailpit in Docker to see the messages in a browser.

**Be honest in the README:** if the app stops after the mail server accepts a message but before the row is updated, that email can be sent twice. Say so, because it shows you understand the pattern.

**Done when**

- [ ] Stopping the app right after the payment is saved still leads to a confirmed booking and an email after a restart.
- [ ] Delivering the same event twice creates one email.
- [ ] With the mail server down, the booking is still confirmed and the email goes out later.
- [ ] Cancelling removes the reminder, and rescheduling moves it.
- [ ] Two dispatchers running together do not process a message twice.
- [ ] A late payment produces a refund and no confirmation email.

**Out of scope:** SMS, WhatsApp and push.

---

## 11. Identity and roles

**Goal:** people sign in, and each role can do only what it should. Keep what you already have and add what is missing.

**API**

| Route                                                                                                | Success                                      |
| ---------------------------------------------------------------------------------------------------- | -------------------------------------------- |
| `POST /auth/register` with `{ email, password, accountType }`, where the type is `client` or `owner` | 201                                          |
| `POST /auth/login`                                                                                   | 200 with an access token and a refresh token |
| `POST /auth/refresh`                                                                                 | 200 with a new pair                          |
| `POST /auth/logout`                                                                                  | 204, revokes the refresh token               |
| `POST /businesses/{businessId}/professionals/{professionalId}/invitations` with `{ email }`          | 201                                          |
| `POST /invitations/accept` with `{ token }`                                                          | 204                                          |

**Permissions**

| Action                                    | Client            | Professional | Owner        |
| ----------------------------------------- | ----------------- | ------------ | ------------ |
| Manage business, team, services and hours | no                | no           | own business |
| See available slots                       | yes               | yes          | yes          |
| Create a booking                          | yes               | no           | no           |
| See bookings                              | own               | own agenda   | own business |
| Cancel or reschedule                      | own, 2-hour limit | no           | own business |

A user can hold more than one role. For example, an owner can also be a professional.

**Rules**

- Use ASP.NET Core Identity to hash passwords. **[choice]** The minimum is 12 characters, with no forced symbols.
- The access token lasts 60 minutes, as you already decided. The refresh token lasts 14 days, works once, and is stored only as a hash.
- Using an old refresh token again revokes every token from that sign-in, because it may have been stolen.
- A wrong email and a wrong password give the same 401.
- Limit sign-in attempts to 5 per minute for each email and IP.
- Nobody can register as a professional. They become one by accepting an invitation.
- An invitation works once, expires after 7 days and is stored as a hash. The signed-in user's email must match it.
- Check ownership in the application layer as well as the role. A role alone never gives access to a business.

**Needs an ADR:** accepting an invitation touches two modules. My suggestion is that Catalog saves `user_id` on the professional and publishes `ProfessionalLinked`, and Identity then adds the role. No module writes to another's tables. The user gets the new role at the next token refresh.

**Errors:** 400 validation, 401 not signed in, 403 wrong role, 404 not yours, 409 `email_taken`, 409 `invitation_invalid`, 429 too many attempts.

**Done when**

- [ ] Every cell in the permissions table has an integration test.
- [ ] A test fails if any endpoint has no authorization rule, except a short list of public ones.
- [ ] Reusing an old refresh token signs that session out.
- [ ] A used, expired or wrong-email invitation is refused.
- [ ] Passwords and tokens never appear in the logs.

**Out of scope:** social login, two-factor authentication and password reset. Mention them in the README as next steps.

---

## 12. Polish

**Goal:** a recruiter understands the project in 2 minutes and can run it in 5.

**k6 load tests**

| Scenario | Load                                      | Pass when                                       |
| -------- | ----------------------------------------- | ----------------------------------------------- |
| Race     | 500 clients, one request each, same slot  | exactly one 201, 499 responses with 409, no 5xx |
| Browse   | 50 slot searches per second for 2 minutes | p95 under 200 ms and errors under 1%            |

- Create users and tokens in the k6 `setup`, and make sure the rate limit does not affect the test.
- Write the pass conditions as k6 thresholds, so the command fails when they fail.
- 200 ms is a starting target. Measure first, then publish the real numbers with the machine you used.

**OpenAPI**

- Every endpoint has a summary, its auth requirement, its error codes and an example.
- The `Idempotency-Key` header and the webhook signature are documented.

**CI on GitHub Actions**

- On every pull request: restore, build with warnings as errors, format check, then unit, architecture and integration tests.
- Protect `main` so a failed check blocks the merge.
- Run k6 from a manual workflow, because shared runners give unstable timings.

**README, in this order**

1. One sentence on the problem: no double bookings, ever.
2. The k6 race result as an image, near the top.
3. How to run it with one command, plus demo users.
4. A diagram of the modules and one of the booking states.
5. Why a simple "is it free?" check fails, and how the constraint fixes it.
6. Links to the ADRs, the known trade-offs and the next steps.

**Done when**

- [ ] A clean clone runs by following only the README.
- [ ] CI is green, with a badge in the README.
- [ ] Both k6 scenarios pass and their results are published.
- [ ] A reader can go from booking to a paid, confirmed booking using only the API docs.
- [ ] There are no secrets in the repository or its history.
