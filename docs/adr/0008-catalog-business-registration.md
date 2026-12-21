# 0008. Catalog: the Business aggregate, IANA time zones, persistence and API contract

- Status: Proposed until the #54 PR (all questions Q1 to Q10 decided by the human on 2026-12-21)
- Date: 2026-12-21
- Related: feature "owner registers a business with a name and time zone" (#54 to #58);
  committed with the T1 PR (#54)
- Builds on: ADR 0001, 0002, 0003, 0004 and 0006. Number 0005 is reserved and not in the
  repository; this ADR does not depend on it.

## Choices for the human

All questions are decided. The last column records what a different answer would have changed.

| # | Question | Status / choice | What a different answer would have changed |
|---|----------|-----------------|---------------------------------|
| Q1 | Owner role before registering, or granted by registering | **Decided (2026-12-21):** must already be in the token (`owner` policy) | Granting it on register needs a synchronous call into Identity through `Identity.Contracts` plus a new contract method; T3 and T4 grow and a cross-module write appears. New ADR |
| Q2 | Name rules | **Decided (2026-12-21):** trim, Unicode NFC, 1 to 100 characters, no control characters | `BusinessName` and the check constraint only |
| Q3 | Businesses per owner | **Decided (2026-12-21):** many | One per owner: unique index on `owner_id` alone, code `catalog.conflict.owner_already_has_business` |
| Q4 | Uniqueness scope | **Decided (2026-12-21):** per owner, case-insensitive, through a case-insensitive unique index. Chosen: `citext` | — |
| Q5 | How "owner" is checked | **Decided (2026-12-21):** A, role claim in the JWT via `ICurrentUser` | — |
| Q6 | Another owner's business | **Decided (2026-12-21):** 404, same body as unknown | 403 would reveal existence |
| Q7 | Rate limit on POST | **Decided (2026-12-21):** none now | A per-user policy (partitioned by user id, not client address) in `Slotify.Api` |
| Q8 | Include GET by id | **Decided (2026-12-21):** yes, now (#58); it gives `Location` a real target | Without it, `Location` points to a route that does not exist yet |
| Q9 | Business name in logs | **Decided (2026-12-21):** never; log ids only | None (stricter is always allowed) |
| Q10 | Time zone validation | **Decided (2026-12-21):** `TimeZoneInfo.TryFindSystemTimeZoneById` plus a check that rejects Windows ids (section 3) | — |

## Context

Catalog today has an empty `CatalogDbContext` in the `catalog` schema and no domain, application,
repository or unit of work. ADR 0006 section 3 set the repository and unit-of-work convention for
Identity only. A business is the anchor for every later Catalog and Booking rule (professionals,
services, working hours, slots), and its time zone decides how local working hours become
instants, so the identifier must be portable and stable.

Facts known about .NET 10 time zones (to be verified on both OSes by T1, see "Verification"):

- `TimeZoneInfo.TryFindSystemTimeZoneById` accepts both IANA and Windows ids on every OS. It
  converts between them through ICU. `TimeZoneInfo.HasIanaId` tells which kind was found.
- On Linux the data comes from the OS (`/usr/share/zoneinfo`, package `tzdata`); on Windows from
  the registry plus ICU for IANA ids. Chiseled/distroless images ship neither `tzdata` nor ICU
  unless the `-extra` variant is used. With `InvariantGlobalization`, IANA and Windows ids cannot
  be converted.
- The repository has no Dockerfile and no CI workflow today; Aspire publishing picks the base
  image.

## Decision

### 1. Aggregate shape (Catalog.Domain)

- `Business` aggregate: `Id` (`Guid.CreateVersion7()`), `OwnerId` (`Guid`), `Name`
  (`BusinessName`), `TimeZone` (`BusinessTimeZone`). Private parameterless constructor for EF Core,
  private setters, no public mutators in this scope.
- `Business.Register(Guid ownerId, string? name, string? timeZone)` returns `Result<Business>`.
  It validates both fields and reports **all** field errors in one failure:
  `catalog.validation.business_invalid` with field errors keyed `name` and `timeZone`.
- An empty `ownerId` is a programming error (it always comes from the token), so it throws
  `ArgumentException`, as ADR 0001 point 1 allows. It is not a validation result.
- `OwnerId` is a plain `Guid`. Catalog.Domain and Catalog.Application never reference any
  Identity project.
- `CatalogException` and `CatalogErrors` in Catalog.Domain, same shape as `IdentityException`
  (`Exception.Data` keys from ADR 0001 point 4). Codes: `catalog.validation.business_invalid`,
  `catalog.conflict.business_name_taken`, `catalog.not_found.business`.

### 2. `BusinessName`

- Input is trimmed, then normalized to Unicode NFC. Valid if 1 to 100 UTF-16 characters after
  that and no character is `char.IsControl` (blocks newlines and log/header injection).
- `Value` is the trimmed, NFC value with the user's casing. It is what is stored, so `"Acme "`
  and `"Acme"` are the same name. Case-insensitive comparison is left to the database (section
  5); the domain has no separate normalized key.

### 3. `BusinessTimeZone`: IANA only, BCL only (Q10)

- Pre-check before any lookup: 1 to 64 characters, only `A-Z a-z 0-9 _ + - /`, no `..` segment,
  no leading `/`. This keeps file-path input away from the OS lookup on Linux.
- Valid if `TimeZoneInfo.TryFindSystemTimeZoneById(input, out var zone)` succeeds,
  `zone.HasIanaId` is true and `zone.Id == input` (ordinal). The last two conditions are the
  check that rejects Windows ids (`E. South America Standard Time`); offsets (`-03:00`, `UTC-03`)
  and wrong casing are rejected too.
- Stored and returned exactly as given. `UTC` and `Etc/*` ids are accepted (they are IANA).
- No new package. The value object keeps only the id string, not the `TimeZoneInfo`.
- Startup self-check in `AddCatalogModule()`: resolve `UTC` and `America/Sao_Paulo` with the
  same rule and fail startup with a clear message if either fails. This turns a missing `tzdata`
  or ICU in a container into a startup error instead of every registration returning 400.
- Deployment rule: the Api image must contain `tzdata` and ICU (the default Debian-based
  `aspnet` image does; chiseled needs `-extra`), and `InvariantGlobalization` stays off.

### 4. Repository and unit of work (extends ADR 0006 section 3 to Catalog)

- `IBusinessRepository` in Catalog.Domain: `void Add(Business)` and
  `Task<Business?> GetByIdAsync(Guid id, CancellationToken)`. No generic repository.
- Internal EF Core implementation in Catalog.Infrastructure. It never saves.
- `ICatalogUnitOfWork` in Catalog.Application: `Task<Result> SaveChangesAsync(CancellationToken)`,
  implemented by `CatalogDbContext`, same as `IIdentityUnitOfWork`. The handler saves once per
  command.
- `SaveChangesAsync` translates only a `PostgresException` with SQL state `23505` and constraint
  `ux_businesses_owner_name` into `catalog.conflict.business_name_taken`, then clears the change
  tracker. Every other database error propagates (becomes 500). Application never sees EF Core or
  Npgsql types.
- This convention now covers two modules. A future module-wide convention must match it.

### 5. Table `catalog.businesses` (Q4: `citext`)

| Column | Type | Notes |
|--------|------|-------|
| `id` | `uuid` | Primary key `pk_businesses`, value generated never |
| `owner_id` | `uuid not null` | No foreign key (other schema, ADR 0006 section 2) |
| `name` | `citext not null` | Trimmed, NFC value from `BusinessName`. Check constraint `ck_businesses_name_length`: `char_length(name) BETWEEN 1 AND 100` (`citext` takes no length modifier, so the database needs this to enforce the same limit as the domain) |
| `time_zone` | `varchar(64) not null` | IANA id |

- `CatalogDbContext` declares `modelBuilder.HasPostgresExtension("citext")`, so the migration
  creates the extension (`CREATE EXTENSION IF NOT EXISTS citext`).
- Unique index `ux_businesses_owner_name` on `(owner_id, name)`. Because `name` is `citext`, the
  index compares case-insensitively. Its leading column serves lookups by owner, so **no separate
  `owner_id` index** is created.
- The database decides uniqueness (ADR 0006 section 9). A pre-check in the handler is not
  needed.
- Verified in T2 (#55): the extension lands in schema `public` (database-wide; it adds types and
  functions, not tables, so the "no tables in `public`" test still holds). A test asserts it.
  EF generated `AlterDatabase().OldAnnotation("Npgsql:PostgresExtension:citext", ...)` in the
  migration's `Down`, which would drop the extension; it was removed by hand, so `Down` only
  drops the table and leaves `citext` for other modules.

### 6. Application (Catalog.Application)

- MediatR command `RegisterBusiness(Guid OwnerId, string? Name, string? TimeZone)` returning
  `Result<RegisteredBusiness>`; query `GetOwnedBusiness(Guid OwnerId, Guid BusinessId)` returning
  `Result<BusinessDetails>`.
- The ownership check lives in the query handler (ADR 0006 section 1): a business whose `OwnerId`
  differs from the caller gives the same `catalog.not_found.business` as an unknown id.
- Meter `Slotify.Catalog` through `IMeterFactory`, registered in ServiceDefaults. Counter
  `slotify.catalog.businesses_registered` with tag `outcome` in `success | invalid | duplicate`
  only.
- Logs carry business id, owner id and outcome. **Never the business name or the time zone
  input** (the name can contain a person's name; Q9 / LGPD).

### 7. HTTP contract (Slotify.Api)

| Route | Policy | Success | Errors |
|-------|--------|---------|--------|
| `POST /v1/catalog/businesses` | `owner` | 201, body `{id, name, timeZone}`, `Location: /v1/catalog/businesses/{id}` | 400 `catalog.validation.business_invalid` (`errors.name`, `errors.timeZone`); 400 `bad_request` for malformed JSON; 401; 403; 409 `catalog.conflict.business_name_taken`; 500 |
| `GET /v1/catalog/businesses/{id}` | `owner` | 200 `{id, name, timeZone}` | 400 `bad_request` for a malformed id; 401; 403; 404 `catalog.not_found.business` (unknown or not yours); 500 |

- The owner id comes only from `ICurrentUser.UserId` (Q5, option A). The request body has no
  `ownerId`; an extra `ownerId` property is ignored.
- The GET route must not use a `:guid` route constraint, because that turns a malformed id into
  a routing 404. The id is bound as `Guid` (or parsed) so it gives a 400 ProblemDetails.
- No mapper change: `catalog` and `not_found`/`conflict`/`validation` are already in the
  `ResultProblemMapper` pattern.
- OpenAPI: `ProducesValidationProblem`, `ProducesProblem` for every status above, and a
  description that a role added through `PUT /v1/identity/me/roles/owner` needs a new sign-in.
- No rate limit now (Q7). The existing limiter partitions by client address; if one is added
  for authenticated routes it should partition by user id.

### 8. Definition of done per PR

- The extra DoD items (OpenAPI updated, metrics added) are checked on every PR. Where an item
  does not apply, the PR marks it "N/A" with a one-line reason, never leaves it blank. Example
  for T1 and T2: "N/A: domain and persistence only, no endpoint and no handler."

## Alternatives considered

- **NodaTime with `DateTimeZoneProviders.Tzdb`.** Stricter than the BCL (canonical TZDB ids
  only) and independent of the OS, with no `tzdata`/ICU dependency, and better DST handling
  (gaps, overlaps) for Booking later. Not chosen now: a new third-party package in Domain for one
  validation (Q10). It stays the path to revisit when Booking converts local working hours to
  instants; switching changes `BusinessTimeZone` only, because only the id is stored.
- **Hard-coded allow-list of IANA ids.** Fully deterministic, but goes stale and is long.
- **Unique expression index on `(owner_id, lower(name))`.** No extension and no extra column,
  but EF Core cannot model an expression index: it would be raw SQL in the migration, invisible
  in the model snapshot, so later migrations could drift from it unnoticed. Rejected.
- **`normalized_name` column filled by the domain (`ToLowerInvariant`) with a unique index on
  `(owner_id, normalized_name)`.** Collation-independent and unit-testable, but an extra column
  that must always be kept in sync with `name`. Rejected in favour of `citext`.
- **Pre-check for an existing name before insert.** Racy; the unique index is the guarantee.
- **403 for another owner's business.** Reveals that the id exists. Rejected (Q6).
- **Q5 option B (synchronous `Identity.Contracts` query on each request).** Fresh roles without
  re-sign-in, but a runtime dependency from Catalog on Identity and a call per request. Not
  chosen; kept as the fix if the trade-off in Consequences becomes a problem.

## Consequences

- **`citext` trade-offs (Q4).** It needs the `citext` extension. It is in PostgreSQL contrib,
  present in the official `postgres` image (and so in Testcontainers), and is a trusted extension
  (PostgreSQL 13+), so a non-superuser with `CREATE` on the database can install it; the
  migration creates it. A managed PostgreSQL must allow it. Its case folding is `lower()` under
  the database's locale (`LC_CTYPE`), not .NET's invariant rules; for business names this is
  acceptable. Two names that differ only in Unicode composition are made equal by the NFC step
  in the domain, not by `citext`.
- **Known trade-off: stale roles in the token (Q5).** Roles are read from the JWT. A token lives
  up to 60 minutes and cannot be revoked (ADR 0006). So a new owner must sign in again before
  registering, and a user who loses the `owner` role could still register businesses until the
  token expires. Today roles are never removed, so the second case cannot happen yet. Accepted
  for now; revisit with short-lived tokens plus refresh, or an `Identity.Contracts` check
  (option B), when role removal becomes a real flow.
- Time zone validity depends on the host's `tzdata`/ICU. Hosts with different data versions can
  disagree on rare, recently added ids. The startup self-check catches a missing database, not a
  stale one.
- Catalog.Infrastructure gains references to Catalog.Application and Catalog.Domain;
  Catalog.Domain and Catalog.Application gain `Divino.OperationResult`; Catalog.Application gains
  `MediatR` and `Microsoft.Extensions.Logging.Abstractions` (all already pinned).
- Architecture tests must enforce: Catalog.Domain/Application/Contracts reference no Identity
  project and no EF Core/Npgsql/ASP.NET Core; only `Slotify.Api` reads `ICurrentUser` for Catalog
  endpoints; no generic repository type in Catalog.

## Verification (done in T1, #54, 2026-12-21)

The section 3 rule (pre-check, then `TryFindSystemTimeZoneById`, `HasIanaId`, ordinal
`zone.Id == input`) was run with a small script on both OSes. The unit tests in
`Slotify.Catalog.Tests` (45 tests for `BusinessName`, `BusinessTimeZone` and `Business`) cover the
same inputs and more.

- Windows: Windows 11 (10.0.26300), .NET 10 (the script was pinned to net10.0; an earlier run on the .NET 11.0.1 runtime gave the same table). The unit tests also pass on .NET 10 on Windows.
- Linux: `mcr.microsoft.com/dotnet/sdk:10.0` in Docker (Ubuntu 24.04, .NET 10.0.16, `tzdata` and ICU 74
  present). The unit tests also passed there (42 of 42); that run was before the 3 invalid UTF-16 tests were added, which do not involve time zones.

| Input | Windows | Linux | `zone.Id` returned by the lookup |
|-------|---------|-------|----------------------------------|
| `America/Sao_Paulo` | accept | accept | `America/Sao_Paulo` (echoes input) |
| `UTC` | accept | accept | `UTC` (echoes input) |
| `Etc/GMT+3` | accept | accept | `Etc/GMT+3` (echoes input) |
| `america/sao_paulo` | reject | reject | `America/Sao_Paulo`: the lookup ignores case and returns the canonical casing, so the ordinal check rejects it |
| `E. South America Standard Time` | reject | reject | found with `HasIanaId` false; the pre-check also rejects it (space and dot) |
| `-03:00` | reject | reject | not found; the pre-check rejects it (`:`) |
| `../../etc/passwd` | reject | reject | the pre-check rejects it (`..`) |
| empty string | reject | reject | the pre-check rejects it |

Findings:

- On both OSes `zone.Id` echoes the input for valid IANA ids, so the ordinal-equality rule needs no
  change.
- Windows ids are rejected on both OSes. Because the pre-check already stops ids with spaces, the
  `HasIanaId` check is the second line of defence for Windows ids written without spaces.
- Both hosts had `tzdata` and ICU. A host without them (chiseled image, `InvariantGlobalization`) was
  not tested here; the startup self-check in section 3 is what covers it, and it belongs to a later
  task.
