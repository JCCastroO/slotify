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

Verified facts (2026-12-21, issue #5):

- Version 5.0.0, published 2026-11-18, MIT license. Targets `net8.0`, `net10.0` and
  `net11.0`, with zero dependencies (no ASP.NET Core, EF Core or MediatR).
- The namespace and assembly name are `OperationResult`, not `Divino.OperationResult`.
- `Result` and `Result<T>` are structs. Factories: `Result.Success()`,
  `Result.Success<T>(value)`, `Result.Error(exception)`, `Result.Error<T>(exception)`.
  Members: `IsSuccess`, `Exception`, `TryGetValue(out T)`, `GetValueOrDefault()`,
  `ErrorIs<TException>()`.
- The error is a plain `System.Exception`. It carries **no category and no code**.
- Union pattern matching on results needs C# 15 / .NET 11, so it is not used.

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
   `BookingErrors` class), built with the per-module exception of point 4. There is no
   shared error catalogue project.
4. **Error category and code.** Divino errors carry neither, so (human decision,
   2026-12-21, issue #5) each module defines an exception subclass in its Domain, for
   example `BookingException : Exception` with a `Code`. It is returned through
   `Result.Error` and not thrown. Codes follow the convention
   `<module>.<category>.<name>` (for example `booking.conflict.slot_unavailable`),
   where `<category>` is one of `validation`, `business`, `not_found`, `conflict`,
   `unexpected`. The category is read from the code. This is a naming convention, not
   a new Result type.
   **Decided in issue #10:** the module exception writes its code to the BCL
   `Exception.Data` under the key `slotify.error.code`, and, for validation, field
   errors as `Dictionary<string, string[]>` under `slotify.error.field_errors`. The Api
   mapper reads only those keys, with no reference to module Domain types and no
   reflection. A missing or malformed code, or an unknown category, maps to 500.
5. Domain depends on the package: verification shows it has no framework
   dependencies.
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
