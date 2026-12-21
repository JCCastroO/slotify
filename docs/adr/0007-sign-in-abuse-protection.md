# 0007. Abuse protection for registration and sign-in

- Status: Accepted
- Date: 2026-12-21
- Related issues: #41 (trusted client address), #40 (request limit), #42 (sign-in block)
- Builds on: ADR 0001, 0003, 0004 and 0006 (choice H5)

## Decisions from the human (2026-12-21)

All recommended options were accepted.

| # | Choice | Decision | Alternative not chosen |
|---|--------|-------------|------------------|
| P1 | Where counters live | In the Api's memory, with one Api instance | Redis, added to the AppHost now |
| P2 | What a sign-in block applies to | The pair of email and client address | The email alone |
| P3 | Default limits | Register: 10 per 10 minutes per client. Sign-in: 20 per minute per client. Block: 5 failed attempts per 15 minutes | Other values; all are configuration |
| P4 | Forwarded headers | Ignored unless trusted proxies are configured | Trust any sender (the framework's automatic mode) |

## Context

`POST /v1/identity/register` and `POST /v1/identity/sign-in` are anonymous and hash passwords.
Without limits they can be used to guess passwords or exhaust CPU. ADR 0006 requires protection
before the Api is exposed publicly.

Facts checked locally on 2026-12-21, in the installed 10.0.16 reference pack and the Aspire
17.0.2 package documentation:

- `Microsoft.AspNetCore.RateLimiting` and `Microsoft.AspNetCore.HttpOverrides` are in the
  shared framework, so no package is needed. The limiter's default rejection status is 503.
- `ForwardedHeadersOptions.ForwardLimit` defaults to 1. `KnownNetworks` is obsolete in favour of
  `KnownIPNetworks`.
- **When Aspire publishes a .NET project, it sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` by
  default.** `DisableForwardedHeaders()` exists for `DotnetProjectResource`, the type our AppHost
  uses.
- Redis is not in the AppHost, by an earlier human decision (ADR 0003).

Unverified (no web access). The developer checks these and records the result here:

- That the automatic mode above clears the known proxies, so it accepts `X-Forwarded-For` from
  any sender, and the exact configuration key it reads.
- That `ForwardedHeadersOptions` trusts loopback by default.
- That the built-in limiters cannot use a `TimeProvider`, and that a rejected fixed-window lease
  carries `RetryAfter`.

## Decision

### 1. Two independent protections

| Protection | Counts | Key | Where |
|------------|--------|-----|-------|
| Request limit | Every request to the route | Client address, separately per route | `Slotify.Api` |
| Sign-in block | Failed sign-in attempts | Email and client address together | Identity module |

The request limit protects CPU and slows guessing across many emails. The block slows guessing
against one email. All three tasks are required before public exposure.

### 2. Client address

- The client is the connection's remote address. An IPv4-mapped IPv6 address is treated as IPv4.
  An IPv6 address is reduced to its /64 network, because one subscriber usually controls a whole
  /64. A missing address uses one shared key.
- Section `TrustedProxies`: `Addresses`, `Networks` (CIDR) and `ForwardLimit` (default 1, from 1
  to 5).
- With no address and no network configured, forwarded headers are ignored.
- When configured, `X-Forwarded-For` and `X-Forwarded-Proto` are accepted only from those
  sources. Framework default entries are cleared first. This middleware runs before all others.
- Invalid entries and networks that cover every address (`0.0.0.0/0`, `::/0`) stop the Api at
  startup.
- The AppHost calls `DisableForwardedHeaders()`. The Api also refuses to start if the automatic
  mode is enabled, because it would bypass this configuration.
- If `X-Forwarded-For` arrives while no proxy is trusted, the Api logs one warning per process,
  without the address.

### 3. Request limit

- The built-in rate limiting middleware, with one fixed-window policy per route and no queue.
  Only these two endpoints have a policy. There is no global limiter.
- It runs before the request body is read, so invalid requests count too.
- Section `RateLimiting`, with `Register` and `SignIn`, each with `PermitLimit` (1 to 10,000) and
  `Window` (1 second to 24 hours).

### 4. Sign-in block

- Port `ISignInAttemptLimiter` in `Identity.Application`, with two asynchronous operations: start
  an attempt (allowed, or refused with the time left) and clear. The implementation is an internal
  singleton in `Identity.Infrastructure`, using `TimeProvider`.
- Handler order: input validation (400), start the attempt (429 if refused), user lookup, one
  password verification, then clear on success.
- **The attempt is counted before the password is verified.** Counting afterwards would let many
  parallel requests pass the check together. As a result, an attempt that ends in a technical
  error also counts.
- The first attempt opens a window. After `MaxFailedAttempts`, attempts are refused until the
  window ends. Refused attempts do not extend it. The correct password is refused too.
- The key is a SHA-256 of the normalized email and the client key. Emails and addresses are not
  held in readable form. A malformed email uses its trimmed, lowercased text and is counted in
  the same way.
- Whether the email exists is never consulted before the refusal, so existing, unknown and
  malformed emails behave the same.
- Section `Identity:SignInBlock`: `MaxFailedAttempts` (default 5, from 3 to 100), `Window`
  (default 15 minutes, from 1 minute to 24 hours), `MaxTrackedKeys` (default 100,000, from 1,000
  to 1,000,000).
- Expired keys are removed. If the store is full, new keys are allowed without being tracked and
  a warning is logged at most once a minute. Refusing instead would let an attacker stop everyone
  from signing in. The request limit still applies.

### 5. HTTP errors (extends ADR 0001 point 4 and ADR 0004)

- New error category `rate_limited`, mapped to 429. The type link is RFC 6585 section 4.
- A module error can carry its waiting time as a `TimeSpan` in `Exception.Data`, under
  `slotify.error.retry_after`.
- The middleware uses the fixed code `rate_limited`. The block uses
  `identity.rate_limited.sign_in_blocked`.
- Both send ProblemDetails in the ADR 0004 shape, with `Retry-After` in whole seconds, rounded up,
  at least 1. Both are counted in `slotify.api.failed_results`.

## Limits of this design

- **One instance only.** With N instances, the real limits are up to N times higher. A restart
  clears all counters.
- **Many addresses are not stopped.** An attacker with many addresses gets a separate allowance
  for each one, both for one email and for CPU. This needs protection in front of the Api.
- **A leaked password that is tried once per account is not stopped.** That needs MFA or a
  breached-password check.
- **People sharing an address share its limits** (offices, mobile carriers). Someone on the same
  address can still block a given email from there.
- **A proxy that is not configured makes every user look like one client.** They would share one
  limit, and the block would act on the email alone. This is safe against bypass but harms real
  users, so the deployment must configure it.
- **Registration still answers 409 for an existing email** (ADR 0006). The limit only slows this.

## Alternatives considered

- **Redis counters now.** Correct across instances and restarts. But it adds a resource, a
  package, a custom limiter and a decision about what happens when Redis is down, for a
  deployment with one instance. Needed before a second instance; this ADR is revisited then.
- **PostgreSQL counters.** Shared and durable with no new technology, but every attempt becomes a
  database write, which gives an attacker another resource to exhaust.
- **Block by email alone.** Stops guessing from many addresses, but anyone who knows an email can
  keep its owner locked out.
- **Both keys, with a higher limit for the email alone.** Still allows a deliberate lockout, only
  at a higher cost. Can be added later if metrics show attacks from many addresses.
- **Delaying responses instead of refusing.** Holds connections open and does not limit parallel
  attempts.
- **Counters on the `User` aggregate.** Unknown emails have no user, so behaviour would differ and
  reveal which emails exist.

## Consequences

- No new package or infrastructure.
- Moving the block to a shared store replaces one class. The request limit would need a different
  limiter.
- `Slotify.Api` needs a new category in its mapper, with tests.
- Tests that send many requests to these routes must raise the limits in configuration.
- The first deployment must run one instance and configure its proxies. The README states both.
- Architecture rules to check: `Identity.Application` uses no ASP.NET Core type and receives the
  client key as plain text. Only `Slotify.Api` reads the remote address or forwarded headers.
