# 0009. Catalog: Service and Professional aggregates, persistence and API contract

- Status: Accepted (decisions Q1 to Q12 confirmed by the human on 2026-12-22)
- Date: 2026-12-22
- Related: feature "owner adds professionals and services" (issues #64 to #75); committed with the #64 PR
- Builds on: ADR 0001, 0003, 0004, 0006 and 0008 (same conventions unless stated here)

## Decisions taken

| # | Question | Decision |
|---|----------|----------|
| Q1 | Professional linked to an Identity user | No. The owner creates a plain record. No `user_id` column and no index until the invite/accept flow is designed (new ADR). An extra `userId` in a request body is ignored |
| Q2 | Service and professionals | A service belongs to the Business; many-to-many with professionals (#74, #75) |
| Q3 | Price | `priceInCents` (`int`), currency fixed to `BRL` (ISO 4217) |
| Q4 | Duration | Integer minutes, multiple of 5, 5 to 480. The 5-minute grid also simplifies slot calculation in Booking |
| Q5 | Who manages | Only the owner of the business; another owner's business gives 404. Clients will need to read services when Booking arrives (later ADR) |
| Q6 | Name uniqueness | Unique per business, case-insensitive, for **services only**. Professionals may share a name ("Ana Silva" twice); the id tells them apart |
| Q7 | Scope | Create and read only. Editing and deactivation must be planned before real use: until then a wrong price cannot be fixed |
| Q8 | Name rules | Same rules as `BusinessName`, in separate types (`ServiceName`, `ProfessionalName`) so they can diverge |
| Q9 | Price range | 0 to 10 000 000 cents (R$ 0,00 to R$ 100.000,00). Zero is valid (free evaluations) |
| Q10 | List size | No pagination. The limit applies **on create**: at most 100 services and 50 professionals per business; one more gives 409. Lists return everything, so nothing disappears silently. **Amended by ADR 0010:** only active items count, and reactivation also checks the limit |
| Q11 | Same user twice in one business | Rule kept for the invite flow; no column or index now (see Q1) |
| Q12 | Assign a service already assigned | Success with no effect: 204. Two simultaneous identical requests both succeed |

## Context

ADR 0008 created the `Business` aggregate and the Catalog conventions (repository per aggregate,
`ICatalogUnitOfWork`, `23505` translation by constraint name, `citext`, ids only in logs). Services
and professionals are the next Catalog concepts. Booking will later need a service's duration and
price and the professionals who perform it, through `Catalog.Contracts`; that contract is out of
scope here.

## Decision

### 1. Aggregates (Catalog.Domain)

- `Service` and `Professional` are **separate aggregates**, not children of `Business`. Each
  references its business by `BusinessId` (`Guid`). Loading a business with all its services to
  add one would make `Business` a god aggregate and a concurrency hotspot.
- `Service.Create(Guid businessId, string? name, int durationMinutes, int priceInCents)` returns
  `Result<Service>`. All field errors in one failure: `catalog.validation.service_invalid`, keys
  `name`, `durationMinutes`, `priceInCents` (same names as the JSON fields).
- `Professional.Register(Guid businessId, string? name)` returns `Result<Professional>`;
  `catalog.validation.professional_invalid`, key `name`.
- Ids are `Guid.CreateVersion7()`. Empty `businessId` throws `ArgumentException` (ADR 0001 point 1).
- Value objects: `ServiceName`, `ProfessionalName`, `ServiceDuration` (`Minutes`),
  `ServicePrice` (`InCents`, `Currency`). `ServicePrice.Currency` is always `"BRL"`.
- Limits as domain constants: `Service.MaxPerBusiness = 100`, `Professional.MaxPerBusiness = 50`.
- New codes in `CatalogErrors`: `catalog.validation.service_invalid`,
  `catalog.validation.professional_invalid`, `catalog.conflict.service_name_taken`,
  `catalog.conflict.service_limit_reached`, `catalog.conflict.professional_limit_reached`,
  `catalog.not_found.service`, `catalog.not_found.professional`.

### 2. Shared name rule (Q8)

- The trim / NFC / length / control-character / well-formed UTF-16 rule moves from
  `BusinessName` into one `internal static` helper in Catalog.Domain (for example
  `CatalogNameRule.TryNormalize(string?, out string)`). `BusinessName`, `ServiceName` and
  `ProfessionalName` call it. No behaviour change for `BusinessName`; its existing tests are the
  guard. No base record or inheritance between the three value objects, so each can diverge.

### 3. Tables (schema `catalog`, ADR 0003)

`catalog.services`

| Column | Type | Constraint |
|--------|------|------------|
| `id` | `uuid` | `pk_services`, generated never |
| `business_id` | `uuid not null` | `fk_services_businesses` to `catalog.businesses(id)`, `ON DELETE RESTRICT` |
| `name` | `citext not null` | `ck_services_name_length`: `char_length(name) BETWEEN 1 AND 100` |
| `duration_minutes` | `integer not null` | `ck_services_duration`: `BETWEEN 5 AND 480 AND duration_minutes % 5 = 0` |
| `price_in_cents` | `integer not null` | `ck_services_price`: `BETWEEN 0 AND 10000000` |
| `currency` | `char(3) not null` | `ck_services_currency`: `currency = 'BRL'` |

- Unique index `ux_services_business_name` on `(business_id, name)`; its leading column serves
  `ListByBusiness`, so no separate `business_id` index.
- Alternate key `ak_services_business_id` on `(business_id, id)`, target of the composite FK below.

`catalog.professionals`

| Column | Type | Constraint |
|--------|------|------------|
| `id` | `uuid` | `pk_professionals` |
| `business_id` | `uuid not null` | `fk_professionals_businesses`, `ON DELETE RESTRICT` |
| `name` | `text not null` | `ck_professionals_name_length` (not unique, so no `citext`) |

- Alternate key `ak_professionals_business_id` on `(business_id, id)`; it also serves
  `ListByBusiness`.
- No `user_id` column (Q1, Q11).

`catalog.professional_services` (#74)

- Columns `business_id`, `professional_id`, `service_id`; PK
  `pk_professional_services (professional_id, service_id)`.
- **Composite FKs enforce "same business" in the database**:
  `fk_professional_services_professionals (business_id, professional_id)` to
  `professionals (business_id, id)` `ON DELETE CASCADE`, and
  `fk_professional_services_services (business_id, service_id)` to `services (business_id, id)`
  `ON DELETE RESTRICT`.
- Index `ix_professional_services_business_service` on `(business_id, service_id)` (reverse lookup
  for Booking, and the FK lookup).
- Mapped as a collection owned by `Professional` (a private `ServiceIds` set). No repository and
  no aggregate for the join row.

FKs inside the `catalog` schema are allowed: the rule in ADR 0003 forbids cross-module tables, not
cross-aggregate FKs in one module.

### 4. Repositories and unit of work

- `IServiceRepository` and `IProfessionalRepository` in Catalog.Domain, next to
  `IBusinessRepository`: `Add`, `GetByIdAsync`, `ListByBusinessAsync(Guid businessId, ct)`
  returning `IReadOnlyList<T>` ordered by name then id, and `CountByBusinessAsync`. Repositories
  never save. No generic base.
- `CatalogDbContext.SaveChangesAsync` maps `23505` by **constraint name** through one static
  dictionary (`ux_businesses_owner_name`, `ux_services_business_name` to their conflict errors;
  `pk_professional_services` to an "already assigned" signal that the assign handler turns into
  success). Any other error, including `23503`, propagates as 500. Entity mapping moves to
  `IEntityTypeConfiguration<T>` classes so the context does not grow into a god class.
- One migration per PR (`AddServices`, `AddProfessionals`, `AddProfessionalServices`). #65 and #70
  touch the same model snapshot, so they are merged in sequence, not in parallel.

### 5. Application, ownership and limits

- Every command and query takes `OwnerId` (from `ICurrentUser`) and `BusinessId`. The handler
  loads the business with `IBusinessRepository`; unknown or foreign business gives
  `catalog.not_found.business` (404), same as ADR 0008.
- A service or professional whose `BusinessId` differs from the route's `businessId` gives
  `catalog.not_found.service` / `catalog.not_found.professional`.
- **Limits under concurrency (Q10).** Count-then-insert is racy. The add handlers run in one
  transaction that first locks the business row (`SELECT ... FOR UPDATE` on
  `catalog.businesses`, exposed as a repository method such as
  `IBusinessRepository.GetForUpdateAsync`), then counts, then inserts. Adds to one business are
  serialized; adds to different businesses are not. Integration test: with the business one below
  the limit, parallel creates produce exactly one success and the rest 409.
- `Professional.AssignService(Service service)` checks `service.BusinessId == BusinessId`;
  otherwise `catalog.not_found.service`. The composite FKs are the second guard. Assigning an
  already assigned service is a no-op; a concurrent duplicate insert (`23505` on
  `pk_professional_services`) is also treated as success.
- Metrics on meter `Slotify.Catalog`: `slotify.catalog.services_added` (tag `outcome`:
  `success | invalid | duplicate | limit_reached | not_found`),
  `slotify.catalog.professionals_added` (`success | invalid | limit_reached | not_found`),
  `slotify.catalog.service_assignments` (`success | already_assigned | not_found`). Read counters
  follow the existing `BusinessRead` pattern.
- Logs carry ids and outcome only. **Never a professional's name** (personal data, LGPD) nor a
  service name.

### 6. HTTP contract (Slotify.Api, policy `owner`)

| Route | Success | Errors |
|-------|---------|--------|
| `POST /v1/catalog/businesses/{businessId}/services` body `{name, durationMinutes, priceInCents}` | 201 `{id, businessId, name, durationMinutes, priceInCents, currency}`, `Location` to GET by id | 400 validation / `bad_request`; 401; 403; 404 business; 409 `service_name_taken` or `service_limit_reached` |
| `GET /v1/catalog/businesses/{businessId}/services` | 200 `{items: [...]}`, all services | 400; 401; 403; 404 business |
| `GET /v1/catalog/businesses/{businessId}/services/{serviceId}` | 200 | 400; 401; 403; 404 business or service |
| `POST /v1/catalog/businesses/{businessId}/professionals` body `{name}` | 201 `{id, businessId, name}` | 400; 401; 403; 404 business; 409 `professional_limit_reached` |
| `GET .../professionals` and `GET .../professionals/{professionalId}` | 200 (by id includes `serviceIds` once #75 lands) | as services |
| `PUT .../professionals/{professionalId}/services/{serviceId}` | 204, idempotent, also under concurrency | 400; 401; 403; 404 business, professional or service |

- Price is exposed as integer cents plus `currency`, never as a decimal.
- `userId` is **not** accepted in the POST body: an owner could otherwise link any user id to their
  business, and a later "professional sees own agenda" feature would trust that link. Linking
  needs an invite/accept flow (new ADR). An extra `userId` property is ignored.
- No `:guid` route constraints (ADR 0008 section 7). List responses are wrapped in `{items}` so
  pagination can be added later without a breaking change.

## Alternatives considered

- **Services/professionals as children of `Business`.** One aggregate, simple invariants, but
  every write loads and locks the whole business. Rejected.
- **`decimal` price (`numeric(10,2)`).** Readable, but rounding and JSON number precision issues
  across clients. Rejected for integer cents.
- **`TimeSpan` / `interval` for duration.** Richer type, but the 5-minute grid is simpler to
  validate and constrain as integer minutes.
- **No `currency` column while BRL is fixed.** Less storage, but a future multi-currency change
  would be a data migration. Kept, with a check constraint.
- **"Same business" in the domain only.** Simpler, but a second write path could break it.
  Rejected: composite FKs plus the domain check.
- **List ceiling instead of a create limit.** Items past the ceiling would vanish silently.
  Rejected.
- **Counter columns on `businesses` for the limits.** Atomic without a lock, but Service and
  Professional writes would modify the Business aggregate. Rejected for the row lock.
- **Nullable `user_id` now.** A column that is always empty, guarded by an index. Deferred to the
  invite flow.
- **Pre-check for duplicate names.** Racy; the unique index decides (ADR 0008).

## Consequences

- `CatalogDbContext` gains three entity configurations and a constraint-to-error map.
- Catalog now has three repositories; architecture tests must still forbid a generic repository.
- Creates for one business are serialized by the business row lock; acceptable at these volumes.
- `ON DELETE RESTRICT` on `business_id` means deleting a business (not in scope) will need an
  explicit decision.
- **Booking rule (step 6):** a booking copies the service's `price_in_cents`, `currency` and
  `duration_minutes` at booking time, so later changes to a service never alter existing bookings.
  `Catalog.Contracts` must expose these values.
- Editing and deactivation (Q7) need their own plan before real use.
- Clients reading services (Q5) needs a public read policy when Booking arrives.
