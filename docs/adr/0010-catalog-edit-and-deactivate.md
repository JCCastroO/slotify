# 0010. Catalog: editing, deactivating and unassigning services and professionals

- Status: Accepted (decisions confirmed by the human on 2026-12-22)
- Date: 2026-12-22
- Related: feature "owners can edit and deactivate services and professionals" (issues #76 to #90);
  committed with the #76 PR. Fulfils ADR 0009 Q7 ("editing and deactivation before real use")
- Builds on: ADR 0001, 0003, 0004, 0008 and 0009 (same conventions unless stated here)
- Amends: ADR 0009 section 5 and Q10 (limits now count active items only, see section 3)

## Decisions taken

| # | Question | Decision |
|---|----------|----------|
| Q1 | How to deactivate | Soft, `is_active boolean not null default true`, reversible, no hard delete, no `deactivated_at`. Because inactive items stay editable, a professional's name can be anonymized on an LGPD erasure request |
| Q2 | Limits | **Only active items count** toward 100 services / 50 professionals. Reactivation returns 409 when the limit is full. Inactive records are never reused for something else: a former employee's record must not become a new person carrying old assignments and booking history |
| Q3 | Name of an inactive service | Still blocks a new service with the same name (index unchanged). When the existing service is **inactive**, the 409 carries its id and suggests reactivating or renaming it |
| Q4 | Lists | Return all, each with `isActive`; optional `?isActive=true|false`. Lists can now grow past 100/50 (inactive items), but slowly; pagination can wait |
| Q5 | Assignments on deactivation | Kept. A **new** assignment involving an inactive item gives 409. Repeating an **existing** assignment stays 204 even when an item is inactive (ADR 0009 Q12 wins) |
| Q6 | Edit shape | `PUT` full body (service: `name`, `durationMinutes`, `priceInCents`; professional: `name`), 200 with the full representation. `isActive` in the body is ignored |
| Q7 | Concurrent edits | **Deferred, risk recorded** (section 5). When built: `xmin` token and 409 `catalog.conflict.stale_version`, so ADR 0004 does not change |
| Q8 | Status endpoints | Two routes, `POST .../{id}/deactivate` and `/reactivate`, 204, idempotent. They state the intent and allow different rules per action (reactivate checks the limit, deactivate does not) |
| Q9 | Effect on Booking | Edits never alter bookings (ADR 0009 copy rule). Booking refuses inactive services and professionals and hides them from available slots. `Catalog.Contracts` exposes `isActive` when Booking needs it, not now. Future bookings of a deactivated item are kept by default, and the owner is shown how many are affected (Booking ADR) |
| Q10 | Edit an inactive item | Allowed |

## Context

ADR 0009 shipped create and read only, and the human required that mistakes (a wrong price, a
wrong assignment) be fixable before real use. `Service` and `Professional` are separate
aggregates; `Professional` owns its `ServiceIds` collection mapped to
`catalog.professional_services`. Writes go through tracked entities and
`ICatalogUnitOfWork.SaveChangesAsync`, which translates `23505` by constraint name.

## Decision

### 1. Domain (Catalog.Domain)

- `Service.Update(string? name, int durationMinutes, int priceInCents)` returns `Result`, same
  validation, code and field keys as `Service.Create` (`catalog.validation.service_invalid`).
  On failure the aggregate is unchanged. It never touches `IsActive`.
- `Professional.Rename(string? name)` returns `Result`, `catalog.validation.professional_invalid`.
- `IsActive` (`bool`, private setter, `true` on create). `Deactivate()` / `Reactivate()` are
  idempotent and return whether the state changed (`bool`) so the handler can tag the metric.
  The limit is not a domain concern of the single aggregate; the reactivate handler checks it
  (section 3).
- `Professional.AssignService(Service)` check order: pair already assigned gives no-op success;
  else `!service.IsActive` gives `catalog.conflict.service_inactive`; else `!IsActive` gives
  `catalog.conflict.professional_inactive`.
- `Professional.UnassignService(Guid serviceId)`: idempotent, returns whether it removed.
- New codes in `CatalogErrors`: `catalog.conflict.service_inactive`,
  `catalog.conflict.professional_inactive` (both 409 by the ADR 0004 table).

### 2. Persistence

- Migrations `AddServiceIsActive` and `AddProfessionalIsActive`: `is_active boolean not null
  default true`. Existing rows become active. Merged in sequence (shared model snapshot).
- `ux_services_business_name` unchanged: it covers inactive rows. A rename collision is the
  existing `23505` mapping to `catalog.conflict.service_name_taken`. Renaming a service to a
  different casing of its own name must succeed (same row).
- `CountByBusinessAsync` becomes `CountActiveByBusinessAsync` (`WHERE is_active`). The create
  handlers from ADR 0009 use it, so creates also count active items only.
- `IServiceRepository.FindByNameAsync(businessId, name)` (case-insensitive) to enrich the name
  conflict (section 4).
- `ListByBusinessAsync` gains an optional `bool? isActive` filter, still ordered by name then id.
  No new index.
- **Edits write only changed columns.** Handlers load the aggregate tracked and mutate it through
  domain methods. `DbSet.Update`, `Attach` of a detached entity and `ExecuteUpdate` are forbidden
  for these aggregates, because they mark every column modified and a full-body PUT would then
  overwrite a concurrent deactivation. A PUT writes only `name`, `duration_minutes`,
  `price_in_cents`; a status change writes only `is_active`.
- Unassign: when two concurrent DELETEs remove the same row, EF raises
  `DbUpdateConcurrencyException` (0 rows affected) for the second. The unit of work translates
  that case for `professional_services` into the "already done" signal, and the handler returns
  success.

### 3. Limits with deactivation (Q2)

- Creates and **reactivations** are the only operations that can raise the active count. Both
  take the business row lock from ADR 0009 section 5 (`SELECT ... FOR UPDATE` on
  `catalog.businesses`), count active items, then write, in one transaction. So a create and a
  reactivation competing for the last free place are serialized: exactly one succeeds and the
  other gets 409 `service_limit_reached` / `professional_limit_reached`.
- Reactivating an item that is already active is `unchanged` and never checks the limit.
- Deactivation, edits and assignments do not take the lock.
- Required integration test (services and professionals): at limit minus one, a create and a
  reactivation run in parallel; exactly one succeeds.

### 4. Name conflict with an inactive service (Q3)

- On `catalog.conflict.service_name_taken` (create or edit), the handler looks up the existing
  service with `FindByNameAsync`. If it is **inactive**, the error carries `existingServiceId`
  and the detail suggests reactivating or renaming it. If it is active, the error is unchanged
  (no id). The lookup only enriches the error; the unique index stays the guard.
- The API maps `existingServiceId` to a ProblemDetails extension member.

### 5. Races and the deferred optimistic concurrency (Q7)

- **Assign vs deactivate.** Accepted without a lock: the history is serializable as "assign, then
  deactivate", and an assignment on an inactive item is a legal state (Q5). Booking treats
  inactive items as not bookable regardless of assignments. If this ever becomes an invariant,
  use `SELECT ... FOR SHARE` on both rows in the assign transaction.
- **Deactivate vs deactivate.** Both 204; the later one writes nothing or writes `false` again.
- **PUT vs status change.** Disjoint columns (section 2): no lost update.
- **PUT vs PUT (risk accepted for now).** Last write wins. Because the PUT carries the full body,
  a tab with stale data that only changes the name **also silently restores the old price and
  duration**. Accepted while only the owner writes.
- **When built:** map PostgreSQL `xmin` as the concurrency token (no migration); the error is
  409 `catalog.conflict.stale_version`, which fits the existing ADR 0004 mapping. The token
  applies to every update of the row, so status commands must reload and retry once to stay
  idempotent; the ETag must be weak, because assignments change `serviceIds` without changing the
  professional's `xmin`.

### 6. Application and metrics

- Same ownership rules as ADR 0009 section 5.
- Counters on `Slotify.Catalog`:
  - `slotify.catalog.services_edited`: `success | invalid | duplicate | not_found`
  - `slotify.catalog.professionals_edited`: `success | invalid | not_found`
  - `slotify.catalog.services_status_changed` and `professionals_status_changed`: `action`
    (`deactivate | reactivate`), `outcome` (`success | unchanged | limit_reached | not_found`;
    `limit_reached` only with `reactivate`)
  - `slotify.catalog.service_assignments`: adds `inactive`
  - `slotify.catalog.service_unassignments`: `success | not_assigned | not_found`
- Logs: ids, action and outcome only. Never a service or professional name, never old/new price.

### 7. HTTP contract (policy `owner`)

| Route | Success | Errors |
|-------|---------|--------|
| `PUT .../businesses/{businessId}/services/{serviceId}` body `{name, durationMinutes, priceInCents}` | 200 full representation incl. `isActive` | 400; 401; 403; 404 business/service; 409 `service_name_taken` (+ `existingServiceId` when inactive) |
| `POST .../services` (existing) | unchanged | 409 `service_name_taken` gains `existingServiceId` when the existing service is inactive |
| `POST .../services/{serviceId}/deactivate` | 204 | 400; 401; 403; 404 |
| `POST .../services/{serviceId}/reactivate` | 204 | 400; 401; 403; 404; 409 `service_limit_reached` |
| `PUT .../professionals/{professionalId}` body `{name}` | 200 incl. `isActive`, `serviceIds` | 400; 401; 403; 404 |
| `POST .../professionals/{professionalId}/deactivate` | 204 | 400; 401; 403; 404 |
| `POST .../professionals/{professionalId}/reactivate` | 204 | 400; 401; 403; 404; 409 `professional_limit_reached` |
| `DELETE .../professionals/{professionalId}/services/{serviceId}` | 204, idempotent, also concurrent; allowed on inactive items | 400; 401; 403; 404 business/professional/service |
| `PUT .../professionals/{pid}/services/{sid}` (existing) | 204, also when already assigned to an inactive item | adds 409 `service_inactive` / `professional_inactive` for a new assignment |
| `GET` lists | `?isActive=true|false` optional | adds 400 for an invalid value (ProblemDetails) |

- Every service and professional response (POST, GET, PUT) includes `isActive`.

## Alternatives considered

- **Hard delete.** Breaks the "mistakes fixable" goal for referenced rows and future bookings.
- **Inactive items count toward the limit, reactivation never checks it.** Simpler, but a full
  business could only free a place by reusing an inactive record as something else, carrying its
  assignments and booking history. Rejected by the human.
- **`deactivated_at` timestamp.** No requirement yet; can be added without breaking.
- **Partial unique index `WHERE is_active`.** Frees the name of an inactive service, but
  reactivation could then collide. Rejected.
- **`PUT .../{id}/status` body `{isActive}`.** One route, but hides intent and the two actions
  now have different rules. Rejected.
- **`isActive` in the PUT body.** Every edit would write `is_active`. Rejected.
- **412 for `stale_version`.** Needs a new ADR 0004 category. Rejected for 409.
- **Remove assignments on deactivation.** Reactivation would lose the setup. Rejected.

## Consequences

- Owners can fix price, duration, names and assignments before real use (ADR 0009 Q7).
- Lists can exceed 100/50 items through inactive ones; pagination stays deferred, `{items}`
  envelope already allows it.
- Reactivation joins create in taking the business row lock.
- With Q7 deferred, a stale full-body PUT can restore old values (section 5).
- Booking (later ADR): refuse inactive items, hide them from available slots, keep future
  bookings of a deactivated item and show the owner how many are affected; `Catalog.Contracts`
  exposes `isActive` then.
- QA checks that no handler uses `DbSet.Update`/`Attach`/`ExecuteUpdate` on Catalog aggregates.
