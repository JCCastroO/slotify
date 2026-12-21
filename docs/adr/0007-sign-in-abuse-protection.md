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

Verified for #40 on 2026-12-21, with a throwaway console project on the installed 10.0.16 shared
framework (not committed):

- Neither `FixedWindowRateLimiterOptions` (properties: `Window`, `AutoReplenishment`, `PermitLimit`,
  `QueueProcessingOrder`, `QueueLimit`) nor `RateLimiterOptions` (`GlobalLimiter`, `OnRejected`,
  `RejectionStatusCode`) has a `TimeProvider`, and no public member of `System.Threading.RateLimiting`
  or `Microsoft.AspNetCore.RateLimiting` mentions one. The limiters cannot use a controllable clock,
  so tests use a short real window and wait for `Retry-After`.
- A rejected `FixedWindowRateLimiter` lease carries `MetadataName.RetryAfter`. With a 3 second window
  it was 3 seconds, and still 3 seconds after waiting 1.5 seconds: the value is the window length,
  not the time left. The Api sends it as is (rounded up, at least 1), so it can overstate the wait.
  After the full window the next request was acquired.

Verified for #41 on 2026-12-21, with a throwaway console project on the installed 10.0.16 shared
framework (`WebApplication.CreateBuilder` plus `TestServer`, not committed). The same behaviour is
covered by the tests in `Slotify.Booking.Tests` (`TrustedProxiesTests`):

- The automatic mode is read from the host configuration key `FORWARDEDHEADERS_ENABLED`, which is
  what the environment variable `ASPNETCORE_FORWARDEDHEADERS_ENABLED` becomes after the
  `ASPNETCORE_` prefix is removed. Only the text `true` (any case, no spaces) turns it on; `1`,
  `yes` and ` true` do not. When on, `ForwardedHeadersOptions` has `ForwardedHeaders` set to
  `XForwardedFor, XForwardedProto`, `ForwardLimit` 1, and empty `KnownProxies` and
  `KnownIPNetworks`. A request from `203.0.113.9` with `X-Forwarded-For: 1.2.3.4` then had its
  address replaced by `1.2.3.4`, so any sender is trusted.
- With the mode off, `ForwardedHeadersOptions` has `ForwardedHeaders` set to `None`,
  `KnownProxies` equal to `[::1]` and `KnownIPNetworks` equal to `[127.0.0.0/8]`: loopback is
  trusted by default. With `X-Forwarded-For` enabled and nothing else configured, a request from
  `127.0.0.1` was rewritten and one from `203.0.113.9` was not.
- A sender written as IPv4-mapped IPv6 (`::ffff:10.0.0.1`) matches an IPv4 known proxy and an IPv4
  known network. `IPNetwork.TryParse` accepts a non-canonical network (`10.0.0.5/8`) and returns
  its base address (`10.0.0.0/8`), and accepts a scope id in an address (`fe80::1%1`). The Api
  therefore normalizes entries and rejects scope ids and any network covering all addresses,
  including `::ffff:0:0/96` and `::/16`.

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
