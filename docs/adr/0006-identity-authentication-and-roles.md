# 0006. Identity: password sign-in, JWT access tokens and self-service roles

- Status: Accepted
- Date: 2026-12-21
- Related issues: #33 to #39; follow-up #40
- Builds on: ADR 0001, 0002, 0003 and 0004. Number 0005 is reserved and not in the
  repository; this ADR does not depend on it.

## Decisions from the human (2026-12-21)

All recommended options were accepted.

| # | Choice | Decision |
|---|--------|-------------------|
| H1 | Who may grant roles | Each user adds `owner` or `professional` to their own account. Nobody changes another user's roles. No bootstrap owner. |
| H2 | Token lifetime, with no refresh and no revocation | 60 minutes |
| H3 | Password policy | 12 to 128 characters, no composition rules |
| H4 | User model | Own small `User` aggregate, not the ASP.NET Core Identity user and stores |
| H5 | Rate limiting and lockout | Not in these tasks, but required before the Api is exposed publicly (#40) |

## Context

Slotify needs sign-in and three roles: client, professional and owner. Many independent
businesses share one platform, so a role must not give one business power over another.

The repository today has an empty `identity` schema, no authentication, no repository or
unit of work in any module, and an error mapper whose code convention has no 401 category
(ADR 0004 only reserves 401/403).

Facts checked locally on 2026-12-21:

- `PasswordHasher<TUser>` (`Microsoft.Extensions.Identity.Core`) is in the
  `Microsoft.AspNetCore.App` shared framework (10.0.16). `Slotify.Identity.Infrastructure`
  already has that framework reference, so no package is needed. Its documentation states
  PBKDF2, format V3 by default, 100,000 iterations by default.
- `Microsoft.AspNetCore.Authentication.JwtBearer` is **not** in the shared framework.
  10.0.15 is MIT, has a `net10.0` group, and depends on
  `Microsoft.IdentityModel.Protocols.OpenIdConnect` 8.19.2.
- `Microsoft.Extensions.Logging.Abstractions` 10.0.16 exists (local NuGet cache).
- `IMeterFactory` is in the base framework, so Application projects need no package for it.
- Aspire.Hosting 17.0.2 has an `AddParameter` overload that takes a generated default plus
  `secret` and `persist`.

Unverified (no web access): that JwtBearer 10.0.16 exists, that V3 uses HMAC-SHA512 with a
128-bit salt and a 256-bit subkey, and the current OWASP iteration count. The developer checks
these and records the result here.

## Decision

### 1. Roles are capabilities, not authority over a business

- Exactly three roles: `client`, `professional`, `owner`. A user can hold several.
- Registration always creates a `client`. A signed-in user can add `owner` or
  `professional` to **their own** account. Adding a role twice is a no-op. Roles are not
  removed in this scope, so every user always has at least one.
- **Security rule for every module:** a role alone never gives access to a business's data.
  Acting on a business also requires a check, in the module that owns the data, that the
  current user is related to that business. This rule is what makes self-service roles safe.
- There is no platform administrator. If one is needed, it is a separate role and ADR.

### 2. Data model

- `User` aggregate in `Slotify.Identity.Domain`: `Id` (`Guid.CreateVersion7()`), `Email`
  value object, `PasswordHash` (opaque text), and a set of `Role`.
- `Email` is trimmed and lowercased with the invariant culture, at most 254 characters. Only
  the normalized value is stored.
- Table `identity.users`: `id` (primary key), `email` (unique index `ux_users_email`),
  `password_hash`.
- Table `identity.user_roles`: `user_id`, `role` (text, with a check constraint for the three
  values), primary key `(user_id, role)`. A separate table means two concurrent role additions
  cannot overwrite each other.
- Other modules store the user id as a plain `uuid`, with no foreign key across schemas.

### 3. Repository, unit of work and metrics

These conventions apply to the Identity module. Extending them to other modules is a separate
decision.

- `IUserRepository` is in `Identity.Domain`. Its EF Core implementation is internal in
  Infrastructure and never saves.
- `IIdentityUnitOfWork` is in `Identity.Application`, with
  `Task<Result> SaveChangesAsync(CancellationToken)`. `IdentityDbContext` implements it.
- The command handler decides when to save, once per command.
- Handlers log through `ILogger<T>` from `Microsoft.Extensions.Logging.Abstractions`.
- The module has one meter, `Slotify.Identity`, created through `IMeterFactory` in Application
  and registered in ServiceDefaults.

### 4. Passwords

- `IPasswordHasher` port in Application. The Infrastructure implementation wraps
  `PasswordHasher<TUser>`, format V3, with `IterationCount` 210,000 (above the framework
  default; see the verification notes at the end: slightly below current OWASP).
- `SuccessRehashNeeded` counts as success. Rehashing on sign-in is a later task.
- The 128-character maximum is checked before hashing.
- Commands that carry a password must not print it: a record's generated `ToString()` would,
  so it is overridden or a class is used.

### 5. Sign-in does not reveal whether an email exists

- Unknown email, malformed email and wrong password give the same 401 with code
  `identity.unauthorized.invalid_credentials`.
- For an unknown or malformed email the handler still runs one verification, against a dummy
  hash created once by the same hasher with the same parameters. Exactly one verification runs
  on every path that reaches the credential check. This is tested by counting calls on a fake
  hasher, not by measuring time.
- **Limit:** registration returns 409 for an existing email, so existence can still be learned
  there. Closing that needs email confirmation, which is out of scope. Accepted for now.

### 6. Access token

- JWT signed with HS256. The Api both issues and validates it, so a shared key is enough.
- Claims: `iss`, `aud`, `sub` (user id), `jti`, `iat`, `nbf`, `exp`, and one `role` per role.
  No email or other personal data.
- `IAccessTokenIssuer` port in Application, implemented in Infrastructure with
  `JsonWebTokenHandler`.
- Configuration section `Identity:Jwt`:

  | Key | Rule |
  |-----|------|
  | `SigningKey` | Required secret, no default. UTF-8 text of at least 32 bytes, generated randomly |
  | `Issuer` | Default `slotify` |
  | `Audience` | Default `slotify-api` |
  | `AccessTokenLifetime` | Default `01:00:00`, from 1 minute to 24 hours |

- Options are validated at startup in every environment. Error messages never contain the key.
- Under the AppHost the key is a generated, persisted secret parameter passed to the Api.
  Running the Api alone uses user secrets.
- Validation: issuer, audience, lifetime, signature, `HS256` only, 30 seconds of clock skew,
  inbound claim mapping off, role claim type `role`.
- Role changes reach the token at the next sign-in. Issued tokens cannot be revoked. Changing
  the key invalidates all of them.

### 7. Where each part lives

| Part | Project |
|------|---------|
| `User`, `Email`, `Role`, `IUserRepository`, `IdentityException`, `IdentityErrors` | `Identity.Domain` |
| Commands, queries, handlers, `IIdentityUnitOfWork`, `IPasswordHasher`, `IAccessTokenIssuer`, `Slotify.Identity` meter | `Identity.Application` |
| EF Core mapping, repository, hasher, token issuer, JWT bearer scheme, `ICurrentUser` implementation | `Identity.Infrastructure` |
| `ICurrentUser` (`Guid? UserId`, `Roles`), role name constants | `Identity.Contracts` |
| Endpoints, authorization policies, 401/403 ProblemDetails, Swagger scheme | `Slotify.Api` |

- `AddIdentityModule()` registers the bearer scheme, so the Api needs no JWT types.
- Domain does not reference Contracts. A test proves the `Role` values and the Contracts
  constants match.
- Endpoints read `ICurrentUser` and pass the user id into the command, so handlers in other
  modules receive an id and need no reference to Identity.

### 8. HTTP errors (extends ADR 0001 point 4 and ADR 0004)

- New error category `unauthorized`, mapped to 401, with a `WWW-Authenticate: Bearer` header.
- Failures raised by the authorization middleware go through one
  `IAuthorizationMiddlewareResultHandler` in the Api. It writes ProblemDetails in the ADR 0004
  shape with the fixed codes `unauthorized` (401) and `forbidden` (403), and counts them in
  `slotify.api.failed_results`. The body never says why a token was rejected.
- Endpoints that need only a signed-in user, with no particular role, declare the
  `authenticated` policy.
- Every `/v1/` endpoint declares either a policy or `AllowAnonymous`, checked by a test. A
  global fallback policy is not used: it would also turn unknown URLs into 401, and an existing
  test expects 404 for Swagger in Production.

### 9. Concurrency

- The database decides uniqueness. A check before insert is only an optimization.
- `IIdentityUnitOfWork.SaveChangesAsync` translates only the known constraints:
  `ux_users_email` becomes `identity.conflict.email_taken`, and the `user_roles` primary key
  becomes `identity.conflict.role_already_held`. Any other database error propagates.
  Application never sees EF Core or Npgsql types.
- The add-role handler treats `role_already_held` as success.
- With no role removal and no bootstrap, there is no "last owner" race and no startup race.

### 10. Packages

| Package | Version | Referenced by |
|---------|---------|---------------|
| `Microsoft.AspNetCore.Authentication.JwtBearer` | 10.0.16 to match the other ASP.NET Core packages (unverified); fallback 10.0.15 | `Identity.Infrastructure` only |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.16 | `Identity.Application` |

## Alternatives considered

- **Any owner changes any user's roles, plus a bootstrap owner (original draft).** Rejected: the owner of one business could remove or create owners of every other business. It
  also makes a new owner wait for an existing one. If it is ever adopted, the last-owner check
  and the bootstrap must share one PostgreSQL advisory lock inside a transaction (run through EF
  Core's execution strategy, because retries are enabled), and the bootstrap must cope with a
  missing schema outside Development, where nothing is migrated automatically.
- **Owners may grant only `professional`, with `owner` granted by an operator.** Safe between
  businesses, but still needs a bootstrap and blocks self-service.
- **Choosing the role at registration.** Someone already registered as a client could not
  become an owner, because the email is unique. The add-role endpoint is needed anyway.
- **ASP.NET Core Identity with its EF stores.** Brings lockout and token features, but also a
  larger schema and framework types in the model, against the aggregate and
  repository-per-aggregate patterns. Only its password hasher is used.
- **Asymmetric signing (RS256/ES256).** Useful when another service validates tokens. None does.
- **Server-side sessions or opaque tokens.** Immediate revocation, but a lookup per request.
- **External identity provider.** Out of scope and adds infrastructure.
- **Argon2id.** Needs a third-party package.

## Consequences

- Any module can get the caller's id from the authenticated request instead of the body.
- After adding a role, the user must sign in again before the token carries it.
- A stolen token works until it expires.
- Without rate limiting or lockout, sign-in can be brute-forced, and the two anonymous
  endpoints that hash passwords can be used to exhaust CPU (H5).
- Every test project that starts the Api must supply a test signing key.
- Email is personal data. Account deletion and export are not covered.
- `Slotify.Api` needs a new category in its mapper, with tests.
- If a later ADR sets repository or unit-of-work conventions for all modules, it must either
  match section 3 or say how Identity changes.
- Architecture tests must enforce: JWT and IdentityModel packages only in
  `Identity.Infrastructure`. Module boundaries and the EF Core rule are already enforced.

## Verification notes (task #34, 2026-12-21)

- Hash format checked by decoding a hash made by `PasswordHasher<TUser>` on net10.0 (test
  `PasswordHasherTests`): marker byte `0x01`, PRF `2` (HMAC-SHA512), iteration count 210,000, salt
  16 bytes (128 bits), subkey 32 bytes (256 bits), 61 bytes in total. This confirms the V3 algorithm
  stated in section 4.
- OWASP check (live Password Storage Cheat Sheet, read 2026-12-21): the current figure is 220,000
  iterations for PBKDF2-HMAC-SHA512 (600,000 for PBKDF2-HMAC-SHA256); 210,000 is not mentioned. So
  210,000 is slightly below the current figure. It is kept because task #34 fixes it. Whether to
  raise it is an open decision for the human.
- `VerifyHashedPassword` returns `Success` (not `SuccessRehashNeeded`) for 210,000, because the
  framework only asks for a rehash when the stored count is lower than the configured one.

## Verification notes (task #35, 2026-12-21)

- `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16 exists: `dotnet restore` resolved it from nuget.org, with `Microsoft.IdentityModel.*` 8.19.2. The fallback 10.0.15 is not needed.
- That restore also reported a high-severity advisory (GHSA-jhxf-6qff-p2jg, patched in 10.0.16) for the transitive `Microsoft.Bcl.Cryptography` 10.0.2. `Slotify.Identity.Infrastructure` therefore references `Microsoft.Bcl.Cryptography` 10.0.16 directly, to raise the transitive version. This package is not in section 10 and is added only for that reason; it can be removed when JwtBearer pulls a patched version.
