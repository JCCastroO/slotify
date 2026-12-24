# 0014. Catalog: working hours and days off

- Status: Proposed (draft, needs human approval in PR review)
- Date: 2026-12-24
- Related: issue #128 (needs-design); spec `docs/specs/001-project.md` step 4. Feeds #129 to #138 and the
  scheduling read contract #144. Shares the `btree_gist` convention with #160 (Booking)
- Builds on: ADR 0001, 0003, 0004, 0008, 0009, 0010, 0011 and 0012 (same conventions unless stated here)
- Number: 0014 is the next free number at the time of writing. Numbers are assigned at merge time, so the
  file may be renamed if another ADR lands first (0005 is reserved and unused, see ADR 0006)
- Human approval: **Approved by: [pending human review]. Date: [pending]**. Items marked **[choice]**
  come from the spec; items marked **(deviation)** or listed in "Open questions for the human" need an explicit answer

## Decisions taken

All rows are proposals until the approval line above is filled.

| # | Question | Decision |
|---|----------|----------|
| Q1 | Aggregate split | Three aggregates, each with its own repository in `Catalog.Domain`: `Professional` (unchanged), `WeeklySchedule` (one per professional, a **virtual root**: it has no table or id of its own and is rooted at the professional id; it owns the `WorkingInterval` rows) and `DayOff` (one aggregate per range). Neither is a child of `Professional`: it is loaded on every edit, assign and reactivate, and the schedule has its own concurrency rule (same reasoning as ADR 0009 section 1, no god aggregate). They reference the professional by id only. **Departs from the architect note** ("one aggregate per professional" with its own root row): EF cannot map an entity over a `GROUP BY`, so the realistic mapping is a collection of `WorkingInterval` entities loaded by `professional_id` (section 3), wrapped by the domain type `WeeklySchedule` |
| Q2 | Lock target | The **professional row** (`catalog.professionals`), through a new `IProfessionalRepository.GetForUpdateAsync(businessId, professionalId)`. Not the business row: schedules do not touch the 100/50 limits, and the business lock would serialize unrelated owners' work |
| Q3 | Lock mode **(deviation)** | `SELECT ... FOR NO KEY UPDATE`, not the literal `FOR UPDATE` of the issue. It is still a row lock on the professional row, and it is that lock which serializes two week replacements (two `FOR NO KEY UPDATE` on the same row conflict). `FOR UPDATE` would also conflict with the `FOR KEY SHARE` lock that FK checks take, so a concurrent assign (`professional_services` FK) or a day-off insert (`days_off` FK) would block for no reason. Nothing here changes the professional's key, so the weaker mode is enough. The human approves this wording change |
| Q4 | Lock order | One lock only: the professional row. Order inside `work`: lock, then not found, validate, delete-and-insert, save. A handler that ever needs the business row too must take **business first, then professional**. The spec's "lock the professional row first" applies to **week replacement only**. Day-off add and delete do **not** take the professional lock (Q15): the exclusion constraint is their serialization |
| Q5 | Day-of-week encoding | `smallint` ISO 1 (Monday) to 7 (Sunday) in the database, with `ck_working_intervals_day_of_week` (`BETWEEN 1 AND 7`). JSON uses lower-case English names (`monday` to `sunday`). .NET `DayOfWeek` has Sunday = 0, so the mapping is one explicit function in the domain (`IsoDay`), with a test for all 7 values and for Sunday |
| Q6 | Inactive professional | The schedule and days off stay editable, consistent with ADR 0010 Q10. Booking already refuses inactive professionals (ADR 0010 Q9) |
| Q7 | Interval rules | Times are local to the business, multiples of 5 minutes, `start < end`, no crossing midnight, so **the latest end is 23:55** (spec) and the earliest start is 00:00. **[choice]** at most **4 intervals per day** (a lunch break is the gap between two). Touching intervals (`end == next start`) are allowed. A day missing from the list has no work. Duplicate `day` entries in one body are `invalid_interval` on the second entry. At most 7 days |
| Q8 | Day-off rules | A range of local dates, both ends included. One day uses the same date twice. **The 366-day rule is `end_date - start_date + 1 <= 366`**, which in SQL is `end_date - start_date <= 365`. Days off of one professional cannot overlap. A day off in the past is accepted (no requirement to forbid it; a later decision can add it) |
| Q9 | Day-off reason **[choice]** | **No reason or note field.** A free-text reason ("surgery", "sick leave") is health data about a professional under LGPD, and nothing in the product needs it. Adding it later needs its own ADR (legal basis, retention, erasure) |
| Q10 | Error codes | See the table in section 5. ADR 0004 table unchanged: validation 400, conflict 409, not found 404 |
| Q11 | Constraint names | `pk_working_intervals`, `pk_days_off`, `fk_*` composite to `professionals`, `ck_working_intervals_*`, `ck_days_off_range`, `ex_days_off_no_overlap`, plus `ux_working_intervals_professional_day_start` (section 3). Prefixes follow the repo (`pk_/ux_/ck_/fk_/ak_/ix_`) plus `ex_` for exclusion constraints (new, recorded here) |
| Q12 | `btree_gist` convention | Each module that needs it declares `HasPostgresExtension("btree_gist")` itself (`CREATE EXTENSION IF NOT EXISTS` is idempotent, so migrations are independent of merge order). It is installed in **`public`**, like `citext`, so its operator classes are on every module's `search_path` (in `catalog`, Booking's constraint could not find the `uuid` opclass). No `Down` drops it. Shared with #160 |
| Q13 | Raw SQL constraints and drift | EF does not model exclusion constraints, so they are raw SQL in the migration and not in the snapshot (the drift risk ADR 0008 rejected for expression indexes). Mitigation: a Testcontainers test asserts `pg_constraint` has `ex_days_off_no_overlap` with `contype = 'x'`, and that a raw overlapping insert fails with `23P01` |
| Q14 | Commit-unknown strategy (ADR 0011 section 5) | #131 replace week: `ExecuteAsync` with `verifySucceeded: null` (delete-and-insert of the same body is idempotent). #136 add day off: `verifySucceeded` checks the day-off id exists, else a retry after a committed insert hits `pk_days_off` and returns 500 (bug class of ADR 0012). #138 delete: `T` carries the deleted day-off id, and `verifySucceeded` checks that row is gone (Q18) |
| Q15 | Day-off concurrency | No application lock. Two overlapping inserts are serialized by `ex_days_off_no_overlap`: one commits, the other gets `23P01`, which `CatalogDbContext.TryGetConflict` maps by constraint name to `Result.Error` `catalog.conflict.day_off_overlap` (a value, so the strategy never retries it, ADR 0011 section 3). Any unmapped `23P01` still propagates. An in-handler overlap check may be added only as a fast path, never as the guard |
| Q16 | Metric names | On meter `Slotify.Catalog` (section 6): `slotify.catalog.working_hours_sets`, `working_hours_reads`, `days_off_added`, `days_off_lists`, `days_off_removals`, each with an `outcome` tag |
| Q17 | JSON contract | Five routes under `/v1/catalog/businesses/{businessId}/professionals/{professionalId}`, policy `owner`, shapes in section 4 |
| Q18 | Repeated `DELETE /days-off/{id}` | **404** `catalog.not_found.day_off`, not idempotent 204. Reason: it is a delete of a specific resource by id; 404 tells a client that its id is stale or wrong (a day off of another professional or business gives the same 404, so existence is not leaked), and #138 already states it. This differs from ADR 0010 unassign (204), where the target is a relationship the client wants to be absent. A commit-unknown retry would wrongly return 404 for a delete that succeeded, so `verifySucceeded` checks the row is gone (Q14). Mechanics: `IDayOffRepository.RemoveAsync` runs `ExecuteDeleteAsync` and returns the row count; 0 rows is `catalog.not_found.day_off` as a `Result.Error` value. A tracked `Remove` is not used: a 0-row delete would raise `DbUpdateConcurrencyException`, which `TryGetConflict` does not map (it maps only a `PostgresException` inside `DbUpdateException`), so it would surface as a 500. A concurrent delete by someone else also becomes 404 |

## Context

- Spec step 4 defines the week, the 4-interval limit, the 5-minute grid, days off with inclusive ends
  and the 5 routes. Booking (steps 5 to 7) reads this data through `Catalog.Contracts` (#144), so the
  rules must be enforced in the database, not only in code.
- `IProfessionalRepository` has no `GetForUpdateAsync` today. Only `BusinessRepository` locks, with
  `FromSql ... FOR UPDATE`. #130/#131 add the method.
- `CatalogDbContext.TryGetConflict` handles only `23505` today.
- Retries are on (3 retries, 1 s, ADR 0011), so every multi-statement write needs a stated
  commit-unknown strategy.

## Decision

### 1. Domain (Catalog.Domain)

- `WeeklySchedule`: virtual root with no id of its own; `BusinessId`, `ProfessionalId`, list of `WorkingInterval` (id, day, start, end), loaded by `professional_id`.
  `WeeklySchedule.Replace(IReadOnlyList<DayInput>)` returns `Result`: validates the whole body, and on
  failure the aggregate is unchanged. Times are `TimeOnly` (minute precision, multiples of 5).
- `DayOff`: id, `BusinessId`, `ProfessionalId`, `StartDate`, `EndDate` (`DateOnly`).
  `DayOff.Create(...)` returns `Result<DayOff>`; id by `Guid.CreateVersion7()` inside the factory
  (ADR 0009 section 1).
- Repositories: `IWeeklyScheduleRepository` (`GetByProfessionalAsync`, `ReplaceAsync(schedule)`, which issues the DELETE before the INSERT, section 2), `IDayOffRepository`
  (`GetByIdAsync`, `ListAsync(professionalId, from, to)`, `Add`, `RemoveAsync(businessId, professionalId, id)` returning `Task<bool>`: `true` when one row was deleted, `false` when 0 rows. It uses `ExecuteDeleteAsync`, not a tracked `Remove`, so there is no `DbUpdateConcurrencyException`).
  Domain references no EF Core or ASP.NET Core (architecture test).
- No time zone logic here: dates and times are local to the business (spec). The zone lives on the
  business (step 5).

### 2. Replacing the week (Q2, Q3, Q4)

`ICatalogTransactions.ExecuteAsync` with `verifySucceeded: null`. Inside `work`:

1. `professionals.GetForUpdateAsync(businessId, professionalId)` runs
   `SELECT * FROM catalog.professionals WHERE business_id = {b} AND id = {p} FOR NO KEY UPDATE`.
   No row gives 404 (business or professional; a foreign owner's business is also 404, ADR 0009).
   The owner check on the business uses the existing read, outside the lock.
2. Validate and build the new week (400 on failure, nothing written, previous week intact).
3. Delete the professional's `working_intervals` with `ExecuteDeleteAsync` **first**, then insert the new ones, save, commit. The DELETE must precede the INSERT, otherwise an idempotent re-PUT of the same body would hit `ux_working_intervals_professional_day_start`.

Two concurrent PUTs queue on step 1, so the second sees the first's committed week and replaces it:
the result is exactly one of the two bodies, never a mix. Re-running after a commit-unknown rewrites
the same body, so `verifySucceeded: null` is safe. An empty `days` list is valid and clears the week.

### 3. Persistence

All tables in schema `catalog`; migrations merged in sequence (shared model snapshot).

`catalog.weekly_schedules` is **not** created: the aggregate root is represented by the professional
row plus the child rows (`WeeklySchedule` is mapped over `working_intervals` grouped by
`professional_id`), so there is no root row to lock or to keep in sync. This avoids a second table
whose only purpose would be the lock the professional row already provides.

**`catalog.working_intervals`**

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | `pk_working_intervals` |
| `business_id` | `uuid not null` | |
| `professional_id` | `uuid not null` | |
| `day_of_week` | `smallint not null` | `ck_working_intervals_day_of_week`: `BETWEEN 1 AND 7` |
| `start_time` | `time(0) not null` | `ck_working_intervals_grid`: minutes multiple of 5, seconds 0 |
| `end_time` | `time(0) not null` | same grid check, `ck_working_intervals_range`: `start_time < end_time AND end_time <= '23:55'` |

- `fk_working_intervals_professionals`: `(business_id, professional_id)` to `professionals(business_id, id)`
  `ON DELETE CASCADE` (matches `professional_services`, ADR 0009 section 3; the database refuses a
  cross-business row and #144 can query by business).
- `ux_working_intervals_professional_day_start` on `(professional_id, day_of_week, start_time)`:
  a cheap duplicate guard. Overlap and the 4-per-day limit are enforced by the domain under the
  professional lock (Q2); the lock makes that check race-free, so no trigger is needed. Raw writes
  outside the aggregate are not supported.

**`catalog.days_off`**

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | `pk_days_off` |
| `business_id` | `uuid not null` | |
| `professional_id` | `uuid not null` | |
| `start_date` | `date not null` | |
| `end_date` | `date not null` | |

- `fk_days_off_professionals`: composite, `ON DELETE CASCADE`, as above.
- `ck_days_off_range`: `start_date <= end_date AND end_date - start_date <= 365`
  (that is `end_date - start_date + 1 <= 366`, Q8).
- `ex_days_off_no_overlap`: `EXCLUDE USING gist (professional_id WITH =, daterange(start_date, end_date, '[]') WITH &&)`.
  Touching ranges 1-10 and 11-20 are accepted; the same single day twice is rejected.
- `ix_days_off_professional_start` on `(professional_id, start_date)` is **not** added: the gist index
  behind the exclusion constraint serves the `&&` filter of the listing (#137). Revisit with a measured plan.
- The model declares `HasPostgresExtension("btree_gist")` (visible in the snapshot). The `Down` of the
  migration drops only the table (Q12).

### 4. HTTP contract (Q17)

Base: `/v1/catalog/businesses/{businessId}/professionals/{professionalId}`, policy `owner`. Ids are
GUIDs. Times `"HH:mm"`, dates `"yyyy-MM-dd"`. Field keys in 400 responses use the JSON names.

| Route | Success | Errors |
|-------|---------|--------|
| `PUT /working-hours` | 200 saved week | 400 `invalid_interval`, `intervals_overlap`; 401; 403; 404 business/professional |
| `GET /working-hours` | 200 | 401; 403; 404 |
| `POST /days-off` | 201 day off (no `Location`: there is no GET by id) | 400 `day_off_invalid`; 401; 403; 404; 409 `day_off_overlap` |
| `GET /days-off?from=&to=` | 200 | 400 `day_off_range_invalid`; 401; 403; 404 |
| `DELETE /days-off/{dayOffId}` | 204 | 401; 403; 404 business/professional/day off |

`PUT /working-hours` request and 200/GET response (same shape, the week round-trips identically; days
ordered monday to sunday, intervals by `start`; an empty week is `{ "days": [] }`):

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

`POST /days-off` request and 201 response:

```json
{ "startDate": "2027-01-04", "endDate": "2027-01-08" }
```

```json
{ "id": "0192f3a4-7c1e-7b52-9d0e-4f6a2b8c1d3e", "startDate": "2027-01-04", "endDate": "2027-01-08" }
```

`GET /days-off?from=2027-01-01&to=2027-01-31` returns the days off that **intersect** the range
(`start_date <= to AND end_date >= from`, edges included), ordered by `start_date`, then `id`:

```json
{ "items": [ { "id": "0192f3a4-7c1e-7b52-9d0e-4f6a2b8c1d3e", "startDate": "2027-01-04", "endDate": "2027-01-08" } ] }
```

The `{items}` envelope follows ADR 0010. The range of `from`/`to` is capped at 366 days (same rule as
a day off, so the listing cannot be used to scan the whole table); a larger range (`to - from + 1 > 366`) is 400 `catalog.validation.day_off_range_invalid`. Pagination
is out of scope. Endpoints declare `ProducesProblem` for each status above (ADR 0004 point 5).

### 5. Error codes (Q10)

Codes follow ADR 0001 (`<module>.<category>.<name>`), constants in `CatalogErrors`.

| HTTP | Code | When | Field keys |
|------|------|------|------------|
| 400 | `catalog.validation.invalid_interval` | Unknown day, duplicate day, off-grid time, `start >= end`, end after 23:55, more than 4 intervals on a day, malformed `HH:mm` | `days[i].intervals[j]` (or `days[i].day`, `days[i].intervals` for the count) |
| 400 | `catalog.validation.intervals_overlap` | Two intervals of the same day overlap (touching is allowed) | `days[i].intervals[j]` (the later one) |
| 400 | `catalog.validation.day_off_invalid` | `POST /days-off`: missing or malformed date, end before start, more than 366 days | `startDate`, `endDate` |
| 400 | `catalog.validation.day_off_range_invalid` | `GET /days-off`: missing or malformed `from`/`to`, `to` before `from`, or `to - from + 1 > 366` | `from`, `to` |
| 404 | `catalog.not_found.day_off` | Day off does not exist, or belongs to another professional/business | none |
| 409 | `catalog.conflict.day_off_overlap` | `23P01` on `ex_days_off_no_overlap` | none |

Business and professional 404s reuse the existing codes. When a body has several problems the first
in document order is reported per key; `invalid_interval` wins over `intervals_overlap` for the same
interval. These are all 400 (input shape, ADR 0004 table), not 422. A malformed JSON body or an invalid GUID in the route falls to ADR 0004's `bad_request` (framework `BadHttpRequestException`). A well-formed JSON string that is not a valid `HH:mm` (for example `"9am"`) is `invalid_interval`, not `bad_request`: `start` and `end` are bound as strings and parsed by the domain, so the field key points at the interval. Same for dates: a string that is not `yyyy-MM-dd` is `day_off_invalid` (or `day_off_range_invalid` on the listing).

### 6. Application and metrics (Q16)

Counters on meter `Slotify.Catalog` (`CatalogMetrics`), recorded outside the `work` delegate, once, from
the final `Result` (ADR 0011 section 4), outcome by error identity:

| Counter | `outcome` values |
|---------|------------------|
| `slotify.catalog.working_hours_sets` | `success`, `invalid`, `not_found` |
| `slotify.catalog.working_hours_reads` | `success`, `not_found` |
| `slotify.catalog.days_off_added` | `success`, `invalid`, `overlap`, `not_found` |
| `slotify.catalog.days_off_lists` | `success`, `invalid`, `not_found` |
| `slotify.catalog.days_off_removals` | `success`, `not_found` |

Names follow the existing `CatalogMetrics` style (`*_added`, `*_reads`, `*_lists`, plural nouns like `service_assignments`). #131 and #138 say `working_hours_set` and `days_off_removed`; this ADR renames them to the plural form. Each is a new `*Name` constant in `CatalogMetrics`, and the `outcome` tag value comes from `OutcomeTag`. `invalid` covers the 400 validation codes, including `invalid_interval`, `intervals_overlap`, `day_off_invalid` and `day_off_range_invalid` (they are separate `error_code`s on
the API failure counter, ADR 0004 point 6). Logs: ids, counts and outcome only. Never dates of a day
off together with a reason (there is none, Q9), and no interval contents.

### 7. Tests required by this ADR

- Week: invalid PUT leaves the previous week; two concurrent PUTs give one whole body (like
  `EditServiceConcurrencyTests`); 4 intervals accepted, 5 rejected; 23:55 accepted, 23:56 and 24:00
  rejected; Sunday maps to 7 and back.
- Days off: 366 days accepted, 367 rejected (SQL and domain); overlap gives one 201 and one 409 under
  concurrency; touching ranges accepted; filter edge included.
- Persistence: `pg_extension` has `btree_gist`; `pg_constraint` has `ex_days_off_no_overlap`
  (`contype = 'x'`); the cross-business FK refuses; the "public has no tables" check stays green.
- Retries: commit-unknown regression tests for #131, #136 (201 with the same id, one row) and #138
  (204, row gone), like `CatalogRetryRegressionTests`.

## Alternatives considered

- **`WorkingInterval` and `DayOff` as children of `Professional`.** One load, but `Professional` is
  loaded by every edit/assign/reactivate and would drag the whole schedule, and the schedule needs its
  own lock. God aggregate. Rejected.
- **`DayOff` inside `WeeklySchedule`.** Different lifecycle and cardinality (unbounded over time versus
  a fixed week), and the overlap guard is a database constraint. Rejected.
- **A `weekly_schedules` root table to lock.** Needs a row created with the professional or lazily
  (race on first write). The professional row already exists and is the thing being scheduled. Rejected.
- **Lock the business row (ADR 0009 section 5).** Correct but serializes all schedule edits of a business
  with creates and reactivations. Rejected.
- **`FOR UPDATE`.** Works, but blocks FK-checking inserts (Q3). Rejected in favour of `FOR NO KEY UPDATE`.
- **Advisory lock on the professional id.** Invisible to other statements and unrelated to the row.
  Rejected, same as ADR 0009.
- **Upsert or diff the week instead of delete-and-insert.** More code, more ways to leave a mixed week.
  Rejected; at most 28 rows.
- **Overlap check for days off in code only.** Racy. The constraint is the guard (Q15).
- **`daterange` column instead of two dates.** Hides the inclusive end behind `[)` canonicalisation
  (PostgreSQL stores `[a,b+1)`), confusing for readers and EF. The two dates plus an expression in the
  constraint keep the model readable.
- **`btree_gist` in schema `catalog` or per-module copies.** Booking could not resolve the opclass (Q12).
- **Reason/note field on a day off.** LGPD (Q9). Rejected.
- **Idempotent 204 on repeated day-off delete.** See Q18.
- **ISO or .NET numbering of weekday as strings in the DB.** `smallint` with a check is compact, sortable
  and independent of locale.

## Consequences

- Booking can read intervals and days off per business and professional (#144) in a bounded number of
  queries; the database refuses cross-business rows, overlapping days off and out-of-range values.
- `IProfessionalRepository` gains `GetForUpdateAsync`; `CatalogDbContext.TryGetConflict` gains `23P01`
  mapped by constraint name.
- The exclusion constraint is invisible to the EF snapshot (Q13); the assertion test is the guard.
- Replacing a week locks one professional row briefly; assigns and day-off inserts are not blocked
  (Q3). Replacing a week is last-write-wins between two owners' tabs, accepted like ADR 0010 section 5.
- Changing an interval does not touch bookings; how existing bookings behave after a schedule change is
  a Booking decision (step 5+).
- Deleting a professional cascades to both tables (professionals are only deactivated today, ADR 0010).
- Architecture and QA checks: no `DbSet.Update`/`Attach` on the new aggregates; `ExecuteAsync` calls state
  `verifySucceeded`; no `metrics.` inside `work`; Domain references no EF Core.

## Open questions for the human

1. **Q3 wording.** The issue says `FOR UPDATE`; this ADR proposes `FOR NO KEY UPDATE` (same serialization,
   fewer FK blocks). Approve the deviation, or keep the literal `FOR UPDATE`.
2. **Q18.** Repeated day-off delete returns 404 (proposed) or idempotent 204.
3. **Q8.** Should a day off starting in the past be refused (`day_off_invalid`)? Proposed: accepted, no rule in the spec.
4. **Section 4.** The 366-day cap on the `from`/`to` listing range is an addition not in the spec. Keep, or leave the listing unbounded.
5. **Section 3.** No `weekly_schedules` root table (the professional row is the lock). Confirm.
6. **Q11.** `ex_` is a new constraint prefix in the repo.
7. **Numbering.** 0014 may be renumbered at merge if another ADR lands first.
8. Whether a `Location` header on `POST /days-off` is wanted later would require a `GET /days-off/{id}`, not in the spec.
