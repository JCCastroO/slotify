# 0001. Result<T> with Divino.OperationResult, referenced directly by module projects

- Status: Accepted
- Date: 2026-12-20
- Related issue: #5 (Adopt Divino.OperationResult as Result<T>)

## Decisions from the human (2026-12-20)

- Use `Divino.OperationResult` directly. No own `Result<T>`, no wrapper, no
  re-export layer.
- No new projects: the previously proposed `Slotify.BuildingBlocks` shared kernel is
  dropped. Only the existing projects are used.

## Context

The project conventions say "Result<T> inside, ProblemDetails at the API edge", and
`Result<T>` is listed under "Patterns to use". The solution is a modular monolith with
five modules (Catalog, Booking, Payments, Notifications, Identity), each split into
Domain / Application / Infrastructure / Contracts. Other modules may reference only
`<Module>.Contracts`.

Facts NOT yet verified (the developer must check them and record them in the PR):

- Latest version of `Divino.OperationResult` and that it targets `net10.0` or a
  compatible TFM (`netstandard2.x`, `net8.0+`).
- Its license and maintenance state (last release, maintainers).
- Its transitive dependencies. Domain must stay free of framework dependencies
  (ASP.NET Core, EF Core, MediatR).
- Its public API: how success and failure are represented, whether non-generic
  `Result` and `Result<T>` both exist, and whether an error carries a **category**
  (validation, not found, conflict, ...) and a **code**. Issue #10 builds the HTTP
  mapping on this.

## Decision (proposed)

1. `Divino.OperationResult` is pinned once in `Directory.Packages.props` and referenced
   **directly** (`PackageReference` without version) by these layers of a module:
   - `<Module>.Domain`: aggregates return `Result`/`Result<T>` for expected
     business-rule failures (for example, slot already taken). Exceptions remain for
     programming errors and invariant breaches that should never happen.
   - `<Module>.Application`: handlers return `Result`/`Result<T>`.
   - `<Module>.Contracts`: only when a synchronous contract method needs to return
     `Result<T>`. If so, the package becomes part of the public inter-module contract;
     this is accepted.
   Infrastructure and `Slotify.Api` get it transitively and do not need their own
   reference. ServiceDefaults and AppHost do not use it.
2. A module adds the reference **when it first uses it**. Issue #5 wires Booking only;
   the other modules add it with their first domain or application code.
3. **Error definitions are per module**, in `<Module>.Domain` (for example a static
   `BookingErrors` class), built with the error type that Divino provides. There is no
   shared error catalogue project.
4. **Error category and code**, depending on what verification shows:
   - If Divino errors carry a category and a code, use them as they are.
   - If they carry a code but no category, error codes follow the convention
     `<module>.<category>.<name>` (for example `booking.conflict.slot_unavailable`),
     where `<category>` is one of `validation`, `business`, `not_found`, `conflict`,
     `unexpected`. The Api mapper (ADR 0004) reads the category from the code. This is
     a naming convention, not a new Result type.
   - If they carry neither, the developer stops and reports, because #10 cannot be
     built without changing this ADR.
5. Domain may depend on the package **only if** verification shows it has no framework
   dependencies. If it does, the developer stops and reports.
6. Future shared domain primitives (entity / aggregate root base, `IDomainEvent`) are
   defined per module for now. Whether to share them is a later decision.

## Alternatives considered

- **Shared kernel project (`Slotify.BuildingBlocks`) that re-exports the package.**
  One reference point and a shared error catalogue. Rejected by the human: no new
  projects.
- **Own `Result<T>` or a wrapper around the package.** Rejected by the human.
- **Api-side lookup table mapping error code to status** (instead of encoding the
  category in the code). Possible fallback for point 4, but every new error would need
  an Api change, which breaks module autonomy.

## Consequences

- The third-party type sits in the Domain layer of every module that uses it.
  Replacing it later touches domain code in every module. Accepted.
- Error codes are a public, stable contract (they show up in ProblemDetails). Renaming
  one is a breaking change.
- Architecture tests must enforce: `Divino.OperationResult` is referenced only by
  `<Module>.Domain`, `<Module>.Application`, `<Module>.Contracts`, tests, and
  transitively by Infrastructure and Api. ServiceDefaults and AppHost do not reference
  it.
