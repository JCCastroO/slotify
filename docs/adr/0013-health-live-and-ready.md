# 0013. Public liveness and internal readiness endpoints

- Status: Accepted
- Date: 2026-12-23
- Related issues: #124
- Builds on: ADR 0003 (schema per module), 0007 (request limits)

## Decisions from the human (2026-12-23)

- `/health/live` is public. `/health/ready` is internal only and has no rate limit (a 429 would make a healthy app look down).
- `/health` and `/alive` are removed after checking that neither the AppHost nor any Docker/compose health check uses them.

## Context

The Aspire template mapped `/health` and `/alive` only in Development. The spec (step 1) needs a liveness route that works in every environment and a readiness route that proves the database answers.

Checked on 2026-12-23: `EnrichNpgsqlDbContext<T>()` in the Booking, Catalog, Payments, Notifications and Identity modules registers one DbContext health check per context (name contains `DbContext`; Catalog only disables retry, no module disables health checks). The claim "there is no PostgreSQL check" was wrong, so no new package and no custom check is needed.

## Decisions

| # | Decision |
|---|----------|
| D1 | `GET /health/live`: mapped in every environment, `AllowAnonymous`, predicate = tag `live` only (the `self` check). No database access. |
| D2 | `GET /health/ready`: runs only the DbContext checks, which this ADR tags `ready` at startup (`AddReadinessChecks`), each with a 3 second timeout so a stopped database gives 503 within 5 seconds. |
| D3 | Both bodies are the status text only (`Healthy`, `Degraded`, `Unhealthy`, `text/plain`): no check names, exception text or connection string. |
| D4 | Internal-only: the route answers only for requests that arrive on the local port `Health:InternalPort`; any other port, or no setting, gives 404. When the setting exists, the internal URL `http://*:<port>` is appended to the configured public URLs (`urls`, `HTTP_PORTS` or Kestrel endpoints, default `http://localhost:5000`) so they stay bound; calling `ListenAnyIP` was rejected because it makes Kestrel ignore `ASPNETCORE_URLS`. Startup fails if no readiness check is registered. The AppHost declares a `health` http endpoint, receives its port in `Health__InternalPort`, and `WithHttpHealthCheck("/health/ready", endpointName: "health")` uses it. The port must not be published or routed by an ingress. A `Host` header filter was rejected because the client controls it. |
| D5 | No rate limit on `/health/ready` (and none on `/health/live`): the limiter has only named policies for register and sign-in. |
| D6 | `/health` and `/alive` are removed. HTTPS redirection is skipped for `/health*` so probes over plain HTTP are not redirected. |
| D7 | Metric: counter `slotify.api.readiness_failures` on meter `Slotify.Api`, incremented in the readiness response writer when the report is not Healthy. No `IHealthCheckPublisher`, which would poll the database continuously. |
| D8 | Tracing filter excludes `/health/live` and `/health/ready`. |
| D9 | OpenAPI: both routes are excluded from Swagger (`ExcludeFromDescription`). They are infrastructure probes with a status-text body, not part of the versioned business API, and the internal route must not be advertised on the public document. |

## Checked for use of `/health` and `/alive`

- AppHost (`SlotifyApplication.cs`): used `WithHttpHealthCheck("/health")`; now points to `/health/ready`.
- Dockerfiles, docker-compose and CI files: none exist in the repo (searched for `Dockerfile*`, `*.yml`, `*.yaml`, and the strings `health`/`alive`).
- Tests and README: updated to the new routes.

## Consequences

- If the port is exposed by mistake, the route answers only the status text; still, deployment must keep it private.
- `Health:InternalPort` is unset when the Api runs outside the AppHost, so `/health/ready` is 404 until it is set.
- Retries on database connections (ADR 0011) do not apply to the check; the 3 second timeout bounds it.
