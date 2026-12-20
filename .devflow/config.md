# devflow config

## Project

- Name: slotify
- Description: A booking API for local businesses (barbershops, clinics, sports courts) where the core challenge is ensuring that no two customers ever book the same time slot, even when faced with hundreds of simultaneous requests.
- Default branch: main

## Task manager

<!-- read by: product-owner, /devflow:plan, /devflow:next-task -->

- Tool: github-issues
- Location: JCCastroO/slotify + project 7
- Status mapping:
  - Backlog: Backlog
  - Ready: Ready
  - In Progress: In Progress
  - In Review: In Review
  - Done: Done
- Task text language: English

## Product

<!-- read by: product-owner -->

- Users / audience: client, professional, owner
- Max task size: one PR, under one day of work
- Extra definition of done: OpenAPI/Swagger doc updated, Metrics added

## Stack

<!-- read by: architect, developer, qa-reviewer -->

- Language: .NET 10
- Frameworks: ASP.NET Core, EF Core
- Data / messaging: PostgreSQL, Redis, RabbitMQ
- Test framework: xUnit, Testcontainers, k6
- Build: `dotnet build`
- Test: `dotnet test`
- Lint/format: none

## Architecture

<!-- read by: architect, developer, qa-reviewer -->

- Style: Modular monolith
- Layout:
  Modules, one per business area:
  - Catalog: businesses, professionals, services and working hours.
  - Booking: availability and reservations. This is the core, where the double booking protection lives.
  - Payments: the simulated Pix deposit and its webhook.
  - Notifications: email reminders.
  - Identity: users and roles (client, professional, owner).
- Dependency rule:
  Rules that make it a real modular monolith
  - Each module has its own project folders, such as Booking.Domain, Booking.Application, Booking.Infrastructure, plus a small Booking.Contracts project that is the only thing other modules may reference.
  - Each module owns its own database schema in PostgreSQL (booking, payments and so on). No module reads another module's tables.
  - Modules talk in two ways: synchronous calls through the contracts, and integration events (like PaymentConfirmed) through an in-process bus with the Outbox pattern.
  - Architecture tests (NetArchTest or ArchUnitNET) fail the build if one module references another module's internals. Interviewers love this because it proves the boundaries are enforced, not just drawn.
- Patterns to use: Mediator, Repository per aggregate, Result<T>, DDD aggregates, Outbox, Design Patterns, SOLID, Clean Code, TDD
- Patterns to avoid: Generic repository, God classes
- ADR folder: docs/adr

## Conventions

<!-- read by: developer, qa-reviewer -->

- Naming: none
- Error handling: Result<T> inside, ProblemDetails at the API edge
- Logging / observability: structured logs, OpenTelemetry
- API style: /v1/ prefix, kebab-case routes

## Agent notes

<!-- extra rules for one agent: things it must always or never do. "none" is fine. -->

### product-owner

- none

### architect

- none

### developer

- none

### qa-reviewer

- none
