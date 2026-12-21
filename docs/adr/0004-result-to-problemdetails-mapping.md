# 0004. Mapping Result<T> failures to ProblemDetails at the API edge

- Status: Accepted
- Date: 2026-12-20
- Related issues: #10 (Result to ProblemDetails mapper), #11 (IExceptionHandler)

## Decisions from the human (2026-12-20)

- Keep 422 for business-rule violations (table below).
- OpenAPI uses Swashbuckle (generation and UI), Development only (#12).
- No new projects: Api integration tests go in an existing test project (point 7).
- Use `Divino.OperationResult` directly, with no own Result type (ADR 0001).

## Context

Convention: "Result<T> inside, ProblemDetails at the API edge". Routes use the `/v1/`
prefix and kebab-case. The errors of `Divino.OperationResult` are plain exceptions with no
category or code. ADR 0001 says how each failure gets a category and a stable code:
a per-module exception with a code following `<module>.<category>.<name>`. How the
mapper reads that code across modules was decided in #10: `Exception.Data` keys
`slotify.error.code` and `slotify.error.field_errors` (ADR 0001, point 4).

## Decision (proposed)

1. **Mapping table** (single source of truth, in `Slotify.Api`):

   | Error category           | HTTP      | Notes                                               |
   |--------------------------|-----------|-----------------------------------------------------|
   | Validation (input shape) | 400       | `ValidationProblemDetails`, `errors` keyed by field |
   | Business rule violated   | 422       | Request is well formed, domain refuses it           |
   | NotFound                 | 404       |                                                     |
   | Conflict                 | 409       | Includes "slot already booked" / concurrency        |
   | Unauthorized / Forbidden | 401 / 403 | Reserved; used once Identity exists                 |
   | Unexpected / unknown     | 500       | Generic title and detail, never internal messages   |

   A failure whose category cannot be found maps to 500 and is logged as a warning.
2. **Fields**: `status` as in the table. `title` is a short fixed text per category.
   `detail` is the error's user-safe message. `type` is the RFC 9110 section link for
   the status (ASP.NET Core default) until the project publishes its own error docs.
   `instance` is the request path. **Extensions**: `code` (the stable error code) and
   `traceId` (current Activity trace id).
3. **Where**: a mapper in `Slotify.Api` (for example `result.ToHttpResult()` for minimal
   APIs), built on `AddProblemDetails()` / `TypedResults.Problem`. It works only with
   the types `Divino.OperationResult` exposes plus the code convention from ADR 0001.
   Modules never reference ASP.NET Core types for errors.
4. **Unhandled exceptions**: one `IExceptionHandler` in `Slotify.Api` returns a 500
   ProblemDetails with no exception message and no stack trace, in every environment.
   Details go to logs and traces only.
5. **OpenAPI**: endpoints declare `ProducesProblem(...)` / `ProducesValidationProblem()`
   for the statuses they can return. These must show up in the Swashbuckle document
   (Development only).
6. **Metrics**: a counter (for example `slotify.api.failed_results`) tagged with
   `status_code` and `error_code`, created through `IMeterFactory` with its meter
   registered in OpenTelemetry via ServiceDefaults. Decided in issue #10: `error_code` is
   a bounded pattern, not a catalogue: one of the 5 modules (`booking`, `catalog`,
   `payments`, `notifications`, `identity`), one of the 5 categories, and a snake_case
   name of up to 64 characters (`^[a-z][a-z0-9_]{0,63}$`). Anything else is reported as
   the fixed fallback `api.unexpected.unknown`. It is never free text. A second fixed
   value, `unexpected`, is used for unhandled exceptions caught by the `IExceptionHandler`
   (point 4), together with `status_code` 500. The same value is the `code` extension of
   that response. `BadHttpRequestException` (malformed request, body too large) is a
   client error: the handler answers with the exception's own status, generic text, the
   fixed `code` / `error_code` `bad_request`, and logs at Information, not as an error.
   Client aborts are skipped by the framework's exception middleware before any handler.
7. **Test location**: Api integration tests (`WebApplicationFactory<Program>`) go in
   the existing `tests/Slotify.Booking.Tests` project. The sample endpoint is Booking's,
   and the config forbids new projects. That project references `Slotify.Api` and
   `Microsoft.AspNetCore.Mvc.Testing` (version verified and pinned). `Program` exposes
   `public partial class Program`. Later, API tests for other modules go in their own
   module test projects. Mapper behaviour that does not depend on a module is tested
   in Booking.Tests for now, and moving it is a later decision.

## Alternatives considered

- **Throwing exceptions and mapping them in middleware**: contradicts the Result<T>
  convention.
- **Mapping inside each module**: duplicates the table and leaks HTTP into modules.
- **Custom `type` URIs now**: better for clients, but needs a published docs location
  that does not exist yet.
- **Api tests in `Slotify.Architecture.Tests`**: rejected; that project is reserved for
  structural rules.

## Consequences

- A new error category needs a row in this table and a test.
- A new module needs the `error_code` pattern in `Slotify.Api` updated (issue #10).
- 409 is the expected answer to the core double-booking race, and clients can rely on
  it.
- `Slotify.Booking.Tests` references `Slotify.Api`, so it compiles every module. This is
  accepted for now.
