# 0015. Booking: slot calculation, the time library and the Catalog read contracts

- Status: Proposed (draft, needs human approval in PR review)
- Date: 2026-12-24
- Related: issue #141 (needs-design); spec `docs/specs/001-project.md` step 5. Feeds #143, #144, #145, #146,
  #147, #151, #152, #226 and #227
- Builds on: ADR 0006 (section 1, ownership rule), 0008 (time zones), 0009 (Q5, clients reading services),
  0011 (transactions), 0014 (working hours and days off)
- **Amends:** ADR 0008 Q10 (time zone validation), see Q8 and section 6
- Number: **0015 is provisional.** It is the next free number at the time of writing; numbers are assigned
  at merge time, so the file may be renamed if another ADR lands first
- Not decided here (ADR for #142): the Booking aggregate name, state vocabulary, transactions port, 422 vs
  400/409 for booking creation, constraint names, idempotency hash and lock modes
- Human approval: **Approved by: [pending human review]. Date: [pending]**. Decisions D1, D2, the two
  libraries and the two public-read exceptions were already confirmed by the human on 2026-12-23 and are
  marked **[confirmed]**. Items marked **[choice]** were picked by the author and need an explicit answer

## Decisions taken

All rows are proposals until the approval line above is filled.

| # | Question | Decision |
|---|----------|----------|
| Q1 | D1, the slot grid **[confirmed]** | A slot may start every **15 minutes**, counted from the start of each working interval (not from the clock hour). Counting is in **elapsed time** from the instant of the interval start (section 2), which gives the 5 and 13 slots of the spec's New York rows |
| Q2 | D2, the horizon **[confirmed]** | **60 days ahead.** Today (in the business zone) through today + 60 days is bookable; a later date, or a past date, returns 200 with an empty list. Defined as a constant in `Booking.Domain` (`SlotRules`), one place for the calculator and for booking creation (step 6) |
| Q3 | Time library **[confirmed]** | **NodaTime 3.3.7** (Apache-2.0). `InZoneLeniently` is exactly the spec's rule (gap moves forward by the gap size, ambiguous time uses the first). The BCL has no equivalent, and hand-rolling it with `IsInvalidTime` / `GetAmbiguousTimeOffsets` is error-prone. NodaTime ships its own TZDB, so it does not depend on the host's `tzdata`/ICU (ADR 0008 risk) |
| Q4 | Property-test library **[confirmed]** | **CsCheck 5.0.2** (Apache-2.0, has a `net10.0` target, no package dependencies), test projects only. **FsCheck rejected:** it pulls `FSharp.Core` into a C#-only solution |
| Q5 | Versions | Both pinned in `Directory.Packages.props` (CPM), exact versions, no floating ranges. No other package is added by this ADR |
| Q6 | Where NodaTime may appear | Exactly these projects: `Slotify.Booking.Domain` (the calculator API is BCL-only, so the application layer does not need the library), `Slotify.Catalog.Domain` (the `BusinessTimeZone` validator, #226), and the test projects `Slotify.Booking.Tests` and `Slotify.Catalog.Tests`. **Nowhere else**: not in any `*.Contracts`, `*.Infrastructure`, `Slotify.Api`, `Slotify.Catalog.Application`, Identity, Payments or Notifications. This reconciles the architect's "Booking only" wording with the human decision that Catalog's validator uses it (#226). Section 6 gives the enforcing test |
| Q7 | Where CsCheck may appear | `Slotify.Booking.Tests` and `Slotify.Catalog.Tests` only (no production project, not `Slotify.Architecture.Tests`) |
| Q8 | Unknown zone **[confirmed]** | Catalog rejects at registration any id NodaTime's TZDB does not know (400 `catalog.validation.invalid_time_zone`, #226). If Booking still meets one (a business created before #226, or a NodaTime upgrade that changes the id set), it fails with a **clear, logged error code and never falls back to UTC**. Section 5 |
| Q9 | Contract style | `Catalog.Contracts` has BCL types only (`Guid`, `string`, `int`, `bool`, `DateOnly`, `TimeOnly`, `DayOfWeek`), immutable records, no MediatR, no `Result`, no `CatalogException`, no NodaTime, no package reference. One coarse-grained call per use case. Each call returns a **contract-specific status enum** plus the data (section 3) |
| Q10 | Contract list | `IBusinessOwnership` (#143) and `ISchedulingReadContract` (#144), both defined below. Implementations are `internal sealed` in `Catalog.Application`, registered in `AddCatalogApplication`, reads are no-tracking |
| Q11 | Offered services read **[confirmed]** | New route `GET /v1/catalog/businesses/{businessId}/offered-services`, policy `authenticated` (#145). The owner routes stay unchanged. Public-read **exception 1** to ADR 0006 section 1 (section 4) |
| Q12 | Business summary read **[confirmed]** | `GET /v1/catalog/businesses/{businessId}/summary`, policy `authenticated`, returns `{ id, name, timeZone }` only (#227). Public-read **exception 2** to ADR 0006 section 1 (section 4) |
| Q13 | Slots route and shape | `GET /v1/booking/businesses/{businessId}/services/{serviceId}/slots?date=&professionalId=` (the spec route plus the `/v1/booking` prefix, matching the repo's `/v1/<module>/` style). Policy `authenticated`. Response in section 7 |
| Q14 | Slot instants on the wire | ISO 8601 with the **business-zone offset** (`2027-01-15T09:00:00-03:00`), `date` as `yyyy-MM-dd`, `timeZone` as the IANA id. Offsets can differ inside one day across a DST change, so every slot carries its own |
| Q15 | "Now" | Always `TimeProvider` (injectable, fake clock in tests). The pure calculator receives `now` as an `Instant`-equivalent value and never reads a clock |
| Q16 | Metrics | Listed in section 8 |
| Q17 | Inactive vs unknown | The contract distinguishes them with separate statuses; the slots endpoint maps both inactive and unknown service/professional to **404** (spec step 5). Step 6 maps inactive to 409 `item_inactive` (spec). The contract carries enough to do both |

## Context

- Spec step 5 is a pure function, `Calculate(date, zone, workingIntervals, daysOff, busyPeriods, duration,
  now)`, in `Booking.Domain`, fed by the application layer through `Catalog.Contracts` and the `booking`
  schema. Booking.Domain must not reference Catalog.
- ADR 0014 stores local times (`TimeOnly`) and local dates (`DateOnly`) and says the zone lives on the
  business. Converting them to instants is Booking's job, so the zone must be resolved with DST rules.
- ADR 0008 validated the zone with `TimeZoneInfo.TryFindSystemTimeZoneById` plus a Windows-id check, and
  made the image carry `tzdata` and ICU. The BCL zone data and NodaTime's TZDB are separate datasets and can
  disagree by version.
- ADR 0006 section 1 says a role alone never gives access to a business's data. Clients nevertheless have
  to see what a business offers, which ADR 0009 Q5 left for this ADR, and need a way to learn a business's
  name and zone from a link (Q10 of the plan: no search in this scope).
- Downstream: #143 and #144 (contracts), #145 and #227 (public reads), #146 and #147 (calculator and
  DST/property tests), #151 and #152 (query handler and endpoint), #226 (validator).

## Decision

### 1. Packages (Q3 to Q7)

Verified on 2026-12-24 against nuget.org: `NodaTime 3.3.7` and `CsCheck 5.0.2` both exist, and their
nuspec declares licence expression `Apache-2.0`. NodaTime 3.3.7 has a `net8.0` group (no dependencies,
so it runs on .NET 10). CsCheck 5.0.2 has `net10.0` and `net11.0` groups, with no dependencies. The
`dotnet package search` output was not conclusive (it lists old versions first), so the check used the
nuget.org flat-container index and nuspec files.

| Package | Version | Licence | Projects allowed to reference it |
|---------|---------|---------|----------------------------------|
| `NodaTime` | 3.3.7 | Apache-2.0 | `Slotify.Booking.Domain`, `Slotify.Catalog.Domain`, `Slotify.Booking.Tests`, `Slotify.Catalog.Tests` |
| `CsCheck` | 5.0.2 | Apache-2.0 | `Slotify.Booking.Tests`, `Slotify.Catalog.Tests` |

Both are added as `PackageVersion` entries in `Directory.Packages.props` (CPM is on), and a project adds a
`PackageReference` without a version. This ADR adds no package itself; #146 (NodaTime in Booking.Domain),
#226 (NodaTime in Catalog.Domain) and #147 (CsCheck) add them.

`Slotify.Catalog.Domain` exposes **no NodaTime type** in its public API (`BusinessTimeZone` keeps only the
id string, ADR 0008 section 3). The same holds for `Booking.Domain` towards `Booking.Application`: the
calculator takes and returns BCL types and `DateTimeOffset`, and converts to NodaTime inside. That keeps
the library replaceable behind one internal class and keeps the Api free of it.

### 2. The calculator (Q1, Q2, Q14, Q15)

`SlotCalculator` is a static pure class in `Booking.Domain`, no database, no clock, no logging:

```csharp
public static Result<IReadOnlyList<Slot>> Calculate(
    DateOnly date,
    string timeZoneId,
    IReadOnlyList<ProfessionalDay> professionals,   // working intervals and days off already filtered to the weekday/date
    IReadOnlyList<BusyPeriod> busyPeriods,          // professional id, half-open [start, end) in UTC
    TimeSpan duration,
    DateTimeOffset now);

public sealed record Slot(Guid ProfessionalId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
```

The exact record names are for #146; the shape above is the contract of this ADR. It returns a
`Result<IReadOnlyList<Slot>>` (the repo's result type, which `Booking.Domain` already references through
OperationResult): the only failure is an unknown zone, error code `booking.slots.unknown_time_zone`
(section 5); everything else, including a past date, a date beyond the horizon and a day off, is a success
with an empty list. The zone lookup stays inside the calculator, so the handler (#151) maps that one error
and the endpoint (#152) turns it into the response of section 7.

Rules, on top of the spec algorithm:

1. **Zone resolution:** `DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZoneId)`; `null` is the unknown-zone
   failure (section 5).
2. **Today and the horizon:** today is `now` converted to the zone's local date. `date < today` or
   `date > today + 60 days` gives an empty list (200). Both the lower and upper bounds are inclusive days.
3. **Local to instant:** interval start and end become instants with `InZoneLeniently` (`LocalDateTime` to
   `ZonedDateTime`). A gap moves forward by its size; an ambiguous time uses the earlier offset. An
   interval whose end instant is not after its start instant is dropped.
4. **The grid is counted in elapsed time:** candidates start at the interval-start instant and advance by
   exactly 15 real minutes (`Duration`), never by local wall-clock minutes. This is what gives 5 slots on
   2027-03-14 (01:00, 01:15, 01:30, 01:45, 03:00) and 13 on 2027-11-07 in New York.
5. **Keep a candidate** when `candidateEnd <= intervalEnd`, `candidateStart > now` (strictly after), and it
   overlaps no busy period. Overlap is half-open: `[a, b)` and `[c, d)` overlap when `a < d && c < b`, so a
   booking that ends exactly when a slot starts does not block it. Touching working intervals are merged
   first (spec).
6. Sorted by `StartsAt`, then `ProfessionalId`.
7. A professional who does not do the service never reaches the calculator: the application layer passes
   only the candidates the contract returned (the empty candidate set yields an empty list).
8. Spec step 9: expired unpaid bookings count as free. The busy-period query in #149/#151 filters them; the
   calculator stays unaware.

Output offsets: the calculator itself returns `Slot.StartsAt` and `Slot.EndsAt` as `DateTimeOffset` values that already carry the business-zone offset, converted inside `Booking.Domain` (NodaTime `ZonedDateTime.ToOffsetDateTime()`). The handler and the endpoint only serialize them, so the JSON offset is the zone's offset at that instant (Q14) and no NodaTime is needed above the Domain.

### 3. Catalog.Contracts shapes (Q9, Q10, Q17)

Namespace `Slotify.Catalog.Contracts`. The project has no package reference and references no other
project (checked by the architecture test of #143 and by `ModuleBoundaryTests`).

```csharp
// #143
public interface IBusinessOwnership
{
    Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken);
}

// #144 - one call per use case, at most 3 SQL round trips whatever the number of professionals
public interface ISchedulingReadContract
{
    Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken);
}

public sealed record SchedulingQuery(
    Guid BusinessId,
    Guid ServiceId,
    Guid? ProfessionalId,   // null = every active professional who does the service
    DateOnly From,          // inclusive local date
    DateOnly To);           // inclusive local date, To >= From, at most 62 days after From

public enum SchedulingReadStatus
{
    Found,
    InvalidRange,                  // To < From, or more than 62 days
    BusinessNotFound,
    ServiceNotFound,               // unknown id, or of another business
    ServiceInactive,
    ProfessionalNotFound,          // only when ProfessionalId was given; unknown, or of another business
    ProfessionalInactive,          // only when ProfessionalId was given
    ProfessionalDoesNotOfferService // only when ProfessionalId was given
}

public sealed record SchedulingReadResult(SchedulingReadStatus Status, SchedulingData? Data);
// Data is non-null if and only if Status is Found.

public sealed record SchedulingData(
    string TimeZoneId,                         // IANA id, a string; the NodaTime lookup is Booking's job
    ServiceSnapshot Service,
    IReadOnlyList<ProfessionalSchedule> Professionals);   // active professionals who do the service

public sealed record ServiceSnapshot(
    Guid Id, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive);

public sealed record ProfessionalSchedule(
    Guid Id,
    IReadOnlyList<WorkingInterval> WorkingIntervals,   // the whole week, local times
    IReadOnlyList<DayOffRange> DaysOff);               // only ranges that touch [From, To]

public sealed record WorkingInterval(DayOfWeek Day, TimeOnly Start, TimeOnly End);
public sealed record DayOffRange(DateOnly Start, DateOnly End);   // both inclusive
```

Notes:

- `DayOfWeek` is the BCL enum, so no ISO-1-to-7 encoding leaks (ADR 0014 Q5 keeps `IsoDay` inside Catalog).
- The service snapshot is what step 6 copies into the booking (name, duration, price, currency); it
  includes `IsActive` so one call also answers step 6's `item_inactive`.
- `ProfessionalNotFound` also covers a professional of another business (no existence leak, ADR 0009).
- Status precedence when several apply: `InvalidRange`, `BusinessNotFound`, `ServiceNotFound`,
  `ServiceInactive`, `ProfessionalNotFound`, `ProfessionalInactive`, `ProfessionalDoesNotOfferService`.
- A contract status is never a `CatalogException` or a `Result`; Booking maps statuses to its own errors.
- Not in the contract: user ids of professionals (#215), caching (spec step 12).
- The three round trips are, for example: business zone + service (one query), professionals who do the
  service with their working intervals (one query), days off for those professionals in the range (one
  query). #144 asserts at most 3 with a command-counting interceptor.

### 4. The two public-read exceptions to ADR 0006 section 1 (Q11, Q12)

ADR 0006 section 1: a role alone never gives access to a business's data; the module that owns the data
checks the user is related to the business. Clients are, by definition, not related to the businesses they
book. Two routes are therefore **deliberate, documented exceptions**, and are the only ones:

| | Offered services (#145) | Business summary (#227) |
|---|---|---|
| Route | `GET /v1/catalog/businesses/{businessId}/offered-services` | `GET /v1/catalog/businesses/{businessId}/summary` |
| Policy | `authenticated` (any signed-in user, any role) | `authenticated` |
| 200 body | `{ "businessId": "...", "services": [ { "id", "name", "durationMinutes", "priceInCents", "currency", "professionals": [ { "id", "name" } ] } ] }` | `{ "id": "...", "name": "...", "timeZone": "America/Sao_Paulo" }` |
| Returned | active services only, each with its active professionals who do it; professionals with `id` and `name` only | `id`, `name`, `timeZone` and nothing else |
| Never returned | `isActive`, `ownerId`, `businessId` per item, `createdAt`, any inactive item, any professional field beyond `id` and `name` (LGPD minimization) | `ownerId`, `createdAt` |
| Errors | 401 without a token; 404 `catalog.not_found.business` for an unknown id | same |
| Owner route | `GET .../services` unchanged (owner only) | `GET .../businesses/{id}` unchanged (owner only) |
| Why | ADR 0009 Q5: clients need the offering to choose; a new route is safer than loosening the owner route, which returns `isActive` | The owner shares a link with the `businessId`; business search stays out of scope |

Rules for both:

- Handlers do **not** read `ICurrentUser` and apply no ownership check: the data is public to any signed-in
  user by design. A service with no active professional is still listed, with `professionals: []`.
- Inactive services, inactive professionals and unassigned professionals never appear.
- Logs carry the business id and the outcome only, never the business name, service names, professional
  names or the time zone input (ADR 0008 section 6, LGPD).
- Names of the endpoint classes (proposal): `CatalogOfferedServicesEndpoint`, `CatalogBusinessSummaryEndpoint`.
  The test `CatalogCurrentUserTests.The_api_catalog_endpoints_do_read_the_current_user` gains an explicit
  **exception list** with exactly these two names, each with its reason (public read, ADR 0015 section 4).
  Adding a third name needs a new ADR.
- Rate limiting and abuse: these routes need a valid token. No limiter applies to them today
  (`RequestLimits` has only `RegisterPolicy` and `SignInPolicy`); adding one is an option for #145 and
  #227, not a requirement of this ADR. Enumeration of business ids is not a concern: ids from
  `Guid.CreateVersion7()` are time-ordered but not guessable in practice, and the response is public by
  design.

### 5. Unknown zone (Q8)

Two layers, so Booking should never meet the problem:

1. **Catalog, at registration (and any future edit):** `BusinessTimeZone` is valid only if
   `DateTimeZoneProviders.Tzdb.GetZoneOrNull(id)` is non-null (#226). Windows ids and fixed offsets are not
   TZDB ids, so they are still rejected. `America/Sao_Paulo` and `America/New_York` are accepted. The BCL
   `TryFindSystemTimeZoneById` check of ADR 0008 Q10 is **replaced**, not added to: one source of truth
   removes the BCL-vs-TZDB version skew by construction, and Catalog no longer needs `tzdata`/ICU for
   validation. ADR 0008's **ordinal pre-check is kept** (the found zone's id must equal the input
   character for character, `zone.Id == input` on the TZDB zone), so wrong casing is still rejected:
   `america/sao_paulo` stays invalid. Aliases and links are judged by TZDB itself (a link is accepted only
   under its own spelling). `UTC` and `Etc/*` ids stay accepted, as they are today. `TimeZoneSelfCheck`
   calls `BusinessTimeZone.Create`, so `Catalog.Infrastructure` needs no NodaTime reference, but its
   message still blames `tzdata`/ICU; #226 rewords it.
   Error code unchanged: 400 `catalog.validation.invalid_time_zone`.
2. **Booking, if it still meets an unknown id** (a business created before #226, since there are none in
   production this is a safety net; or a NodaTime upgrade that changes the id set): the calculator
   returns a failure, the handler logs it at **Error** level with the business id and the stable code
   `booking.slots.unknown_time_zone` (never the zone string, same rule as ADR 0008), counts it as
   `outcome=unknown_time_zone` (section 8), and the endpoint answers **422** ProblemDetails with that code
   **[choice]**. 422 is kept because the request is well formed and the stored business data is what the
   domain refuses to use (ADR 0004 reserves 422 for a refused business rule); the alternative, a 500 with
   the same stable code, is listed as an open question. It never falls back to UTC, because that would
   offer slots hours off. If #142 picks a different status family for Booking errors, only the status of
   this one mapping changes; the code stays.
   Tests: Catalog rejects `Mars/Olympus_Mons` (an obviously invalid id), a Windows id and a wrong-case id.
   A zone the BCL accepts but TZDB does not know cannot be produced from real data, so the Booking test
   calls the calculator with an id the TZDB does not know (`Mars/Olympus_Mons`) and, where the handler is
   tested, uses a fake contract result returning that id; it asserts the failure, the log with the code
   and the metric outcome.

### 6. The architecture test that enforces the package rule (Q6, Q7)

New tests in `tests/Slotify.Architecture.Tests`, in the existing split style: the rules go in
`PackageReferenceRules` and the facts in `PackageReferenceTests` (next to `ModuleBoundaryTests`):

- **Source projects:** the existing `SolutionFiles.SourcePackageReferences()` scans only `src`. Using it,
  assert that the projects with `PackageReference Include="NodaTime"` are a subset of the allowed `src`
  projects of section 1 (`Booking.Domain`, `Catalog.Domain`), and that no `src` project references `CsCheck`.
- **Test projects:** the existing helper does **not** read `tests/`, so a test-project variant is added (a
  helper in `SolutionFiles` that scans `tests/**/*.csproj`, same shape as the `src` one). With it, assert
  that `CsCheck` appears only in `Slotify.Booking.Tests` and `Slotify.Catalog.Tests`, and that `NodaTime`
  appears in test projects only in those two. A new project referencing either package fails the build
  until this ADR is amended.
- **Projects with no NodaTime at all:** NetArchTest, `Types.InAssembly(...).ShouldNot().HaveDependencyOn("NodaTime")`
  for `Catalog.Contracts`, `Booking.Contracts`, every `*.Infrastructure`, `Catalog.Application`,
  `Booking.Application`, `Slotify.Api` and the Identity, Payments and Notifications projects. This catches
  a transitive use, which the csproj check cannot see (package references flow to dependents).
- **Public surface of the allowed projects:** `HaveDependencyOn("NodaTime")` cannot be used for
  `Catalog.Domain` and `Booking.Domain`, because both use NodaTime internally and it would always fail.
  Instead a reflection test walks the public and protected members of their exported types (method
  return and parameter types, properties, fields, constructors, base types, interfaces, generic
  arguments) and asserts that none is in a `NodaTime` namespace.
- **Contracts have no packages:** `*.Contracts` csproj files contain no `PackageReference` (also asked by #143).
- Existing `ModuleBoundaryTests` stay green; they are not changed.

ADR 0008 is amended by reference: Q10 now reads "validity is NodaTime TZDB membership" (section 5), and
the "no new package" line in its section 3 no longer holds. The startup self-check ADR 0008 asked for
(probing the host's zone data) needs no code change other than rewording its message: `TimeZoneSelfCheck` calls `BusinessTimeZone.Create`, which now checks against the TZDB, so it probes `America/Sao_Paulo` against the TZDB in the same place without a new reference; #226 does the edit and updates ADR 0008's header with a pointer to this ADR.

### 7. OpenAPI: the slots response (Q13, Q14)

`GET /v1/booking/businesses/{businessId}/services/{serviceId}/slots`
Query: `date` (required, `yyyy-MM-dd`), `professionalId` (optional guid). Auth: `authenticated`.

200 `application/json`:

```json
{
  "date": "2027-01-15",
  "timeZone": "America/Sao_Paulo",
  "slots": [
    {
      "professionalId": "0197c2a0-3b1e-7c3a-9f10-2f6c5d8e4a11",
      "startsAt": "2027-01-15T09:00:00-03:00",
      "endsAt": "2027-01-15T10:00:00-03:00"
    }
  ]
}
```

Schema: `date` string (format `date`), `timeZone` string (IANA), `slots` array of
`{ professionalId: uuid, startsAt: date-time with offset, endsAt: date-time with offset }`, sorted by
`startsAt` then `professionalId`. `slots` is `[]` (never `null`) for a day off, a past date or a date beyond
the horizon (200). The Swagger example above is attached to the 200 response.

Error responses (ProblemDetails, ADR 0004; `code` extension):

| Status | Code | When |
|--------|------|------|
| 400 | `booking.validation.invalid_date` | `date` missing, not `yyyy-MM-dd`, or not a real date; also a malformed `professionalId` |
| 401 | | no token |
| 404 | `booking.not_found.service` | business, service unknown, or service inactive (contract `BusinessNotFound`, `ServiceNotFound`, `ServiceInactive`) |
| 404 | `booking.not_found.professional` | professional unknown, inactive, or does not do the service (contract statuses of the same name) |
| 422 | `booking.slots.unknown_time_zone` | the business zone is unknown to the TZDB (section 5) **[choice]** |

The exact `booking.*` code strings are proposals that follow ADR 0004's `<module>.<kind>.<name>` style;
#152 may rename them before merge if the Booking error catalogue (#142) already fixed a style.

### 8. Metrics (Q16)

| Meter | Counter | Tags | `outcome` values | Added by |
|-------|---------|------|------------------|----------|
| `Slotify.Catalog` | `slotify.catalog.contract_calls` | `operation` (`is_owner_of`, `get_scheduling_data`), `outcome` | `is_owner_of`: `owner`, `not_owner`; `get_scheduling_data`: the lower-snake form of each `SchedulingReadStatus` | #143, #144 |
| `Slotify.Catalog` | `slotify.catalog.offered_services_reads` | `outcome` | `success`, `not_found` | #145 |
| `Slotify.Catalog` | `slotify.catalog.business_summaries_read` | `outcome` | `success`, `not_found` | #227 |
| `Slotify.Booking` | `slotify.booking.slot_searches` | `outcome` | `success`, `invalid_date`, `service_not_found`, `professional_not_found`, `unknown_time_zone` | #151 (#152 reuses it) |

`slotify.catalog.business_summaries_read` is kept exactly as written in #227 even though ADR 0014 prefers
plural-noun names (`*_reads`, `*_lists`); renaming it later would break dashboards, so the issue wording
wins. Counters are recorded once per request, outside any transaction `work` delegate (ADR 0011 section 4),
from the final result; the tag values are a closed set (no ids, no names).
The calculator (#146, #147) is pure and records nothing. `Slotify.Booking` is a new meter, registered in
ServiceDefaults like `Slotify.Catalog`.

### 9. Tests required by this ADR

- Calculator (#146): rows 26, 19, 24 (first slot 09:30), 5, 0; touching intervals merged; start inclusive,
  end exclusive; sort order; past date and day 61 empty, day 60 not empty ("today" in the business zone).
- DST (#147): New York 2027-03-14 gives 5 and 2027-11-07 gives 13; CsCheck properties: no slot overlaps a
  busy period, none leaves the working hours, none starts at or before `now`; empty candidate set gives an
  empty list.
- Unknown zone: Catalog rejects at registration; Booking returns the failure, logs the code, never UTC.
- Contracts (#143, #144): a status test per enum value, a range crossing a day off, at most 3 round trips.
- Public reads (#145, #227): client, professional and foreign owner get 200; no inactive item or extra field;
  404 and 401; the exception list in `CatalogCurrentUserTests` names exactly the two endpoints.
- Architecture: section 6.

## Alternatives considered

- **BCL `TimeZoneInfo` for everything.** Keeps zero new packages, but has no lenient resolution (it needs
  `IsInvalidTime`/`GetAmbiguousTimeOffsets` by hand, the exact DST cases the spec tests), and ties results
  to the host's `tzdata`/ICU. Rejected (Q3).
- **FsCheck for property tests.** Rejected: adds `FSharp.Core`. CsCheck is C#-native and has a `net10.0`
  target (Q4).
- **NodaTime in `Booking.Domain` only, keeping the BCL check in Catalog.** This was the architect's
  proposal; it leaves the BCL/TZDB skew to be handled at runtime in Booking. Overridden by the human
  decision: validate once at the door, with the same dataset used later.
- **Fall back to UTC for an unknown zone.** Rejected by the human: wrong offsets would silently offer
  slots at the wrong hours.
- **Loosen the owner routes to also serve clients.** Rejected: the owner routes return `isActive` and
  other owner-only fields, and a role check would stretch ADR 0006 section 1 for every route.
  Separate minimal routes keep the exception small and testable (section 4).
- **Several small contract calls (zone, service, professionals, intervals, days off).** Rejected: N+1
  and four round trips from Booking; one coarse call with at most 3 SQL round trips instead (Q9).
- **Contract returns `Result<T>` or throws `CatalogException`.** Rejected: leaks Catalog internals and the
  shared result type across the module boundary; statuses are explicit and Booking maps them (Q9).
- **A `NodaTime` type in contracts (`LocalTime`, `LocalDate`).** Rejected: would make every consumer depend
  on the library; BCL `TimeOnly`/`DateOnly` carry the same information (Q9).
- **Step the grid in local wall-clock time.** Rejected: on DST days it produces 02:00 times that do not
  exist, or double counts the repeated hour; elapsed time from the interval start matches the spec's
  expected 5 and 13 (section 2).

## Consequences

- Two new packages in CPM, one each for tests (CsCheck) and production (NodaTime), both Apache-2.0, with a
  test that fails the build if another project references them.
- NodaTime now sits in `Catalog.Domain` too, so ADR 0008 Q10 and its "no new package" line are amended;
  `BusinessTimeZone` no longer depends on the host's `tzdata`/ICU, which removes that deployment
  requirement for validation (the image may still keep them for other needs).
- Catalog gains two public-read routes and two contract interfaces; the ownership rule has exactly two
  documented exceptions, listed in a test.
- The slots endpoint and the future booking creation (step 6) share the same calculator, so what is
  offered and what is accepted cannot disagree.
- A NodaTime TZDB upgrade can change observable offsets for future dates when governments change rules;
  that is expected and not a bug. Existing bookings store instants, so they are unaffected.
- Booking has a new error path (`unknown_time_zone`) that should never fire in practice; its metric
  outcome is an alert candidate.
- The clients' flow depends on knowing a `businessId` (shared link); discovery by search stays out of
  scope.

## Open questions for the human

1. **Section 5, HTTP status for an unknown zone in Booking.** 422 is proposed (non-500, with a stable
   code). Confirm, or choose a 500 with the same stable code (the unknown zone is bad stored data, not a
   caller mistake), 409 or 503; #142 may harmonize.
2. **Q6, NodaTime only in `Booking.Domain`, `Catalog.Domain` and the two test projects.** The calculator
   API is BCL-only, so `Booking.Application` does not reference it. Confirm, or allow the application
   layer too.
3. **Section 5, BCL check replaced rather than kept.** Confirm that `BusinessTimeZone` drops the
   `TimeZoneInfo` check entirely (the TZDB check already rejects Windows ids and offsets).
4. **Section 3, `InvalidRange` and the 62-day limit** on the scheduling query is an addition to bound the
   read (60 days of horizon plus a margin); confirm or drop.
5. **Section 4, `offered-services` lists services that have no active professional** with an empty list;
   alternative: omit them.
6. **Section 7, error code strings** (`booking.validation.invalid_date`, `booking.not_found.*`,
   `booking.slots.unknown_time_zone`) are proposals pending the #142 error catalogue.
7. **Section 8, `business_summaries_read` naming** follows the issue, not ADR 0014's plural style.
8. **Numbering.** 0015 is provisional and is assigned at merge time.
