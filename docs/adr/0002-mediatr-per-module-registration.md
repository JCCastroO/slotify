# 0002. MediatR in the Application layer with per-module registration

- Status: Accepted
- Date: 2026-12-20
- Related issue: #6 (Add MediatR to the Application layers)

## Decisions from the human (2026-12-20)

- MediatR is pinned to exactly `[12.5.0]` in `Directory.Packages.props`. The PR records
  the license link for that version. No further license research.
- No new projects. The previously proposed `Slotify.BuildingBlocks.Application` is
  dropped. Where shared pipeline behaviors live is a later decision.

## Context

"Mediator" is a pattern to use in this project. The modular monolith rules: modules
talk synchronously through `<Module>.Contracts` and asynchronously through integration
events on an in-process bus with the Outbox pattern. Each module must be registrable
on its own, and the host (`Slotify.Api`) composes them.

Verified facts (2026-12-21, issue #6):

- MediatR 12.5.0 is licensed Apache-2.0 (nuspec: `<license type="expression">Apache-2.0`,
  https://licenses.nuget.org/Apache-2.0). It ships `net6.0` and `netstandard2.0` assets,
  with no `net10.0` target. It restores and runs on `net10.0` through the `net6.0` asset:
  the Booking tests build the provider, send a request and get the handler's result.
- Calling `AddMediatR` once per module, each with its own assembly, gives a single
  `IMediator` registration that dispatches to handlers from every assembly. The fallback
  in decision 3 is not needed. Covered by
  `One_add_mediatr_call_per_module_yields_a_single_mediator_with_all_handlers`.
- Handlers may be `internal`: the assembly scan finds them.
- `Add<Module>Module(this IHostApplicationBuilder)` needs
  `<FrameworkReference Include="Microsoft.AspNetCore.App" />` in Infrastructure.

## Decision (proposed)

1. **Version**: `<PackageVersion Include="MediatR" Version="[12.5.0]" />`. The exact-match
   range prevents silent upgrades. Upgrades are a separate task.
2. **Who references MediatR**: only `<Module>.Application` projects, `Slotify.Api`
   (composition root) and test projects. Domain and Contracts do not. Infrastructure
   gets it only transitively.
3. **Per-module registration**:
   - `<Module>.Application` exposes `Add<Module>Application(this IServiceCollection)`,
     which registers MediatR handlers from its own assembly only.
   - `<Module>.Infrastructure` exposes `Add<Module>Infrastructure(...)` (DbContext,
     repositories; see ADR 0003) and the module entry point
     `Add<Module>Module(this IHostApplicationBuilder builder)`, which calls both.
   - The Api calls one `Add<Module>Module()` per module and nothing module-internal.
   - The developer verifies that calling `AddMediatR` once per module gives a single
     `IMediator` with the union of handlers. If it does not, the fallback is: each
     Application project exposes an assembly marker and the Api makes a single
     `AddMediatR` call with all module assemblies.
4. **Pipeline behaviors**: a behavior used by one module lives in that module's
   Application project. Behaviors shared by modules (logging, validation, metrics) are a
   **later decision**: no shared project exists, and none is created now. Not part of
   #6.
5. **Requests return `Result`/`Result<T>`** from `Divino.OperationResult` (ADR 0001).
   Handlers do not throw for expected failures.
6. **Notifications vs integration events**:
   - MediatR `INotification` is used only **inside one module**. Domain events are
     declared in `<Module>.Domain` without a MediatR dependency and are
     adapted/dispatched by that module's Application or Infrastructure layer.
   - **Integration events** between modules are plain records in `<Module>.Contracts`,
     never `INotification`, published through the Outbox and the in-process bus. That
     bus is a separate future ADR.
7. MediatR request and handler types are not referenced from other modules. Other
   modules call through Contracts, never by sending another module's request.

## Alternatives considered

- **Single `AddMediatR` call in the Api with all assemblies.** Simpler wiring, but the
  Api must know every Application assembly. Kept as fallback (see 3).
- **Newer MediatR versions or another mediator library.** Not chosen: the human pinned
  12.5.0.
- **MediatR notifications for cross-module events.** Rejected: no durability, no
  Outbox, and modules get coupled through in-memory handler discovery.

## Consequences

- Staying on a pinned 12.x line means no upstream fixes beyond it. Accepted and
  recorded; upgrades go through their own task.
- Architecture tests must enforce: no `MediatR` dependency in Domain or Contracts, and no
  module depends on another module's Application.
- The Api references every module's Infrastructure project (composition root only).
