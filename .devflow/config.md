# devflow config
<!-- Fill in every <...>. Write "none" where nothing applies.
     When done, run /devflow:check. Comments are for you; agents ignore them. -->

## Project
- Name: slotify
- Description: <one or two sentences: what it is and who uses it>
- Default branch: main

## Task manager
<!-- read by: product-owner, /devflow:plan, /devflow:next-task -->
- Tool: <tool>
  <!-- options: clickup | jira | github-issues | azure-boards -->
- Location: <where tasks live>
  <!-- clickup: list id or URL · jira: project key (PAY) · github-issues: owner/repo, optionally "+ project 3"
       azure-boards: org/project, optionally "+ area path team\api" -->
- Status mapping:
  <!-- the status name in YOUR tool for each devflow stage
       azure-boards Agile: New / Active / Resolved / Closed · Scrum: New / Approved / Committed / Done
       github-issues without a project: labels status:backlog, status:ready, ... -->
  - Backlog: <status>
  - Ready: <status>
  - In Progress: <status>
  - In Review: <status>
  - Done: <status>
- Task text language: <language>
  <!-- options: English | Português | Español | ... -->

## Product
<!-- read by: product-owner -->
- Users / audience: <who uses the product>
- Max task size: one PR, under one day of work
- Extra definition of done: <none | e.g. OpenAPI updated, metrics added, docs updated>

## Stack
<!-- read by: architect, developer, qa-reviewer -->
- Language: <language and version>
  <!-- e.g. C# 13 / .NET 9 · TypeScript 5 / Node 22 · Python 3.13 · Java 21 · Go 1.23 -->
- Frameworks: <frameworks>
  <!-- e.g. ASP.NET Core, EF Core · NestJS, Prisma · FastAPI, SQLAlchemy · Spring Boot -->
- Data / messaging: <none | e.g. PostgreSQL, Redis, Azure Service Bus, Kafka>
- Test framework: <e.g. xUnit · Jest/Vitest · pytest · JUnit 5>
- Build: `<command>`
- Test: `<command>`
- Lint/format: `<command | none>`

## Architecture
<!-- read by: architect, developer, qa-reviewer -->
- Style: <style>
  <!-- options: Clean Architecture | Hexagonal (ports & adapters) | Vertical Slice | Layered (N-tier)
       | Modular monolith | Microservices | MVC | other: describe -->
- Layout: <projects/folders and what goes where>
- Dependency rule: <who may depend on whom, or "none">
- Patterns to use: <none | e.g. CQRS, Mediator, Repository per aggregate, Result<T>, DDD aggregates, Outbox, Options>
- Patterns to avoid: <none | e.g. generic repository, service locator, logic in controllers>
- ADR folder: docs/adr

## Conventions
<!-- read by: developer, qa-reviewer -->
- Naming: <none | rules>
- Error handling: <none | e.g. Result<T> inside, ProblemDetails at the API edge>
- Logging / observability: <none | e.g. structured logs, OpenTelemetry>
- API style: <none | e.g. /v1/ prefix, kebab-case routes>

## Agent notes
<!-- extra rules for one agent: things it must always or never do. "none" is fine. -->
### product-owner
- <none | notes>
### architect
- <none | notes>
### developer
- <none | notes>
### qa-reviewer
- <none | notes>
