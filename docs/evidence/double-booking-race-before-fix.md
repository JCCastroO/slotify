# Double-booking race: observed failure before the fix

Recorded on 2026-12-25 against `main` at 0bfb3ac (POST bookings with the check-then-insert fast path from #153/#154, no exclusion constraint yet). The test is `DoubleBookingRaceTests.Parallel_clients_booking_one_slot_get_exactly_one_201_and_one_row` in `tests/Slotify.Booking.Tests`.

## Scenario

- 20 distinct signed-in clients, one professional, one service (60 minutes), one slot (09:00 in the business time zone).
- All 20 `POST /v1/booking/businesses/{businessId}/bookings` requests are released together through a `TaskCompletionSource` start gate and run with real parallel HTTP calls against a real Postgres (Testcontainers).
- Expected: exactly one 201, nineteen 409 `booking.conflict.slot_taken`, one row in `booking.bookings`.

## Observed (8 runs, Skip removed)

| Run | 201 | 409 | Rows in booking.bookings |
|-----|-----|-----|--------------------------|
| 1 | 20 | 0 | 20 |
| 2 | 20 | 0 | 20 |
| 3 | 20 | 0 | 20 |
| 4 | 20 | 0 | 20 |
| 5 | 20 | 0 | 20 |
| 6 | 20 | 0 | 20 |
| 7 | 20 | 0 | 20 |
| 8 | 20 | 0 | 20 |

Failure message of every run: `201s=20, 409s=0, rows=20`. The same slot was booked 20 times: the check-then-insert fast path cannot stop concurrent requests. The fix is the exclusion constraint plus the 23P01 mapping (#160); #166 removes the Skip.

## Reproduce

1. Remove the `Skip = ...` argument from the `[Fact]` in `tests/Slotify.Booking.Tests/DoubleBookingRaceTests.cs`.
2. Run (Docker must be running):

```
dotnet test tests/Slotify.Booking.Tests --filter DoubleBookingRaceTests
```
