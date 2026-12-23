# 0003. EF Core with one DbContext and one PostgreSQL schema per module

- Status: Accepted
- Date: 2026-12-20
- Related issues: #7 (Booking DbContext), #8 (Testcontainers test), #9 (other modules)

## Decisions from the human (2026-12-20)

- One database named `slotify`, with one schema per module: confirmed.
- Migrations applied at startup in Development only: confirmed.
- One PostgreSQL role per module: possible later, recorded as a future option.
- Redis and RabbitMQ stay out of the AppHost for now.
- No new projects.

## Context

Each module owns its own schema in PostgreSQL and no module reads another module's
tables. The AppHost provides a Postgres server resource with a `slotify` database
(#3). The Aspire Npgsql EF Core client integration can wire the connection, health
checks, retries and OpenTelemetry. Package versions (EF Core,
`Npgsql.EntityFrameworkCore.PostgreSQL`, `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`,
`Microsoft.EntityFrameworkCore.Design`, `Testcontainers.PostgreSql`) and their `net10.0`
compatibility must be verified by the developer and pinned in
`Directory.Packages.props`.

## Decision (proposed)

1. **One database `slotify`, one schema per module**: `booking`, `catalog`, `payments`,
   `notifications`, `identity`. `BookingDbContext` lives in
   `Slotify.Booking.Infrastructure`, is `internal` (or at least not referenced outside
   the module), and calls `modelBuilder.HasDefaultSchema("booking")`.
2. **Migrations history table in the module schema**:
   `UseNpgsql(cs, o => o.MigrationsHistoryTable("__EFMigrationsHistory", "booking"))`.
   Each module has its own migration history.
3. **Migrations live in the Infrastructure project** (same assembly as the DbContext,
   so no `MigrationsAssembly` override). A design-time factory
   (`IDesignTimeDbContextFactory<BookingDbContext>`) in Infrastructure lets `dotnet ef`
   run without starting the Api. `Microsoft.EntityFrameworkCore.Design` is referenced
   with `PrivateAssets="all"`.
4. **Connection wiring**: inside `AddBookingModule()` (ADR 0002), Infrastructure
   registers the context with `AddDbContext`/`UseNpgsql`, so the module controls
   schema, history table and options. It then calls
   `builder.EnrichNpgsqlDbContext<BookingDbContext>()` from the Aspire integration for
   health checks, retries and telemetry. The connection string name is the one the
   AppHost exposes for the `slotify` database (#3). The developer verifies that the
   chosen Aspire version supports `Add` + `Enrich`. Fallback:
   `AddNpgsqlDbContext<T>(name, configureDbContextOptions: ...)`.
5. **Migration apply strategy**: in the `Development` environment only, the Api runs
   `MigrateAsync` for every module DbContext at startup, before accepting traffic.
   Outside Development nothing is migrated automatically. The production approach (EF
   bundle or idempotent script in CI, or an Aspire migration worker) is a later
   decision.
6. **Who references EF Core / Npgsql**: `<Module>.Infrastructure`, test projects and
   `Slotify.Api` only. Domain, Application and Contracts must not.
7. **Integration tests with Testcontainers** live in the existing module test project
   (`Slotify.Booking.Tests` for Booking, and so on). No shared test project is created.
   If a fixture is needed in several modules it is duplicated for now; sharing it is a
   later decision.

## Alternatives considered

- **Plain `AddDbContext` without the Aspire integration**: fewer packages, but health
  checks, retries and Npgsql tracing would be wired by hand.
- **`AddNpgsqlDbContext<T>` only**: least code, less control of options. It may enable
  context pooling by default (verify), which constrains the DbContext constructor. Kept
  as fallback.
- **One database per module**: stronger isolation, but more resources and connection
  strings. Rejected; the config prescribes schema per module.
- **Single shared DbContext**: breaks module ownership of tables. Rejected.
- **Separate migration worker project (Aspire pattern)**: candidate for the production
  decision. It would be a new project, so it needs the human's approval.

## Consequences

- Startup migration is unsafe with several concurrent instances. Acceptable only in
  Development. Risk recorded.
- Schema isolation is enforced by convention and tests. Future option (human: "maybe
  later"): one PostgreSQL role per module with grants only on its own schema.
- An empty model may produce a migration that does not emit `EnsureSchema`. The
  Testcontainers test must prove that the `booking` schema and its history table exist
  after migration and that nothing is created in `public`.
- Architecture tests must enforce the reference rule in point 6.

## Verified facts (2026-12-21, issue #7)

- Pinned: `Microsoft.EntityFrameworkCore` and `.Relational` and `.Design` 10.0.16,
  `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`
  17.0.1 (all have `net10.0` assets; the Aspire package requires Npgsql EF 10.0.4),
  `Testcontainers.PostgreSql` 4.17.0 (tests only). `.Relational` is pinned directly to avoid
  an assembly version conflict with the 10.0.15 that Npgsql EF requests.
- `AddDbContext` + `EnrichNpgsqlDbContext` works; the fallback was not needed.
- An empty initial migration still creates the `booking` schema (EF creates it with the
  history table), so no manual `EnsureSchema` is needed.
- Startup migration runs before the host starts its hosted services, which is when the
  OpenTelemetry providers are normally built. The Api therefore calls
  `StartOpenTelemetry()` (ServiceDefaults) right before `MigrateBookingModuleAsync()` in
  Development, so migration spans are traced and exported. Verified against a standalone
  Aspire dashboard: the migration's Npgsql spans (history lookup, `DO $EF$`, `LOCK TABLE`,
  `INSERT INTO booking."__EFMigrationsHistory"`) arrived. Without the call they are lost
  (covered by `StartupTelemetryTests`). `/health/live` and `/health/ready` are filtered from tracing (ADR 0013), so its
  Npgsql child spans are dropped by parent-based sampling; no HTTP endpoint touches the
  database yet. No dedicated EF Core OpenTelemetry package is used (the only one is
  prerelease/beta); Npgsql spans and metrics come from the Aspire integration and the
  `Microsoft.EntityFrameworkCore` meter is added in ServiceDefaults.
- Startup fails loudly if the `slotify` connection string is missing in Development
  (covered by `Development_startup_fails_when_the_slotify_connection_string_is_missing`).

## Applied to the other modules (2026-12-21, issue #9)

- `catalog`, `payments`, `notifications` and `identity` follow the same shape as Booking: an
  internal `<Module>DbContext`, a design-time factory, an options extension and an empty
  `InitialCreate` migration in the module's Infrastructure project, wired through
  `Add<Module>Module()` and `Migrate<Module>ModuleAsync()` in the Api.
- These Infrastructure projects reference no other project yet. Only Booking pulls in its
  Application project (for MediatR); Divino.OperationResult and MediatR are added to a module
  when it uses them.
- Each module test project has its own copy of `ApiFactory` and `PostgresFixture` (point 7).
  `BookingMigrationTests` also asserts that all five history tables exist and `public` stays empty.
