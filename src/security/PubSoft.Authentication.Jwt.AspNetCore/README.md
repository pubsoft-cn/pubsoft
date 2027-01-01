---
purpose: package-level hosting guide for PubSoft.Authentication.Jwt.AspNetCore
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Authentication.Jwt.AspNetCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Authentication.Jwt.AspNetCore/README.zh-CN.md)

`JwtBearer` adapter validating tokens issued by `JwtSigning` or compatible RS256/ML-DSA issuers.

## Registration

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = "https://identity.example";
        options.Audience = "api";
        options.MetadataAddress = "https://identity.example/.well-known/openid-configuration";
    });
builder.Services.AddAuthorization();
app.UseAuthentication();
app.UseAuthorization();
```

## Key Options

| Option | Default | Notes |
|---|---|---|
| `Issuer` / `Audience` | required | exact-match validation |
| `JwksJson` | — | static public JWKS (≤256 KiB, 1–64 unique RSA/AKP keys) |
| `MetadataAddress` | — | OIDC discovery endpoint; mutually exclusive with `JwksJson`/`SymmetricKey` |
| `SymmetricKey` | — | raw bytes, min 256-bit; HS256 mode for shared-secret issuers; mutually exclusive with the other two sources |
| `SymmetricKeyId` | — | optional `kid` enforcement; missing = single-key accept |
| `RequireHttpsMetadata` | `true` | HTTP metadata only for isolated dev environments |
| `BackchannelTimeout` | 15 s | bounded ≤ 2 min; remote fetch uses JwtBearer's cache + unknown-kid refresh |
| `ClockSkew` | 5 s | configurable 0–5 min |
| `NameClaimType` / `RoleClaimType` | `sub` / `role` | claim remapping is disabled otherwise |
| `AllowedAsymmetricAlgorithms` | `[RS256]` | exact asymmetric algorithm allow-list; add ML-DSA explicitly for migration (for example `RS256` + `ML-DSA-65`) |
| `CheckDenylist` | `false` | opt-in revocation check: hashes the raw token (SHA-256) against the registered `ITokenDenylist` (`PubSoft.Security`) on every validated request; requires the denylist registered **before** `AddPubSoftJwtBearer` — fails closed at registration and when the denylist is unreachable per request |
| `DenylistCheckJti` | `false` | with `CheckDenylist`: also check every raw `jti` claim value as a denylist key — per-issuance revocation |
| `DenylistSubjectClaimType` / `DenylistSubjectKeyPrefix` | `""` / `sub:` | with `CheckDenylist`: non-empty claim type checks `prefix + value` for every value of that exact wire claim — whole-subject permanent-ban revocation (deny `sub:42` once and even never-before-seen tokens of that subject fail — post-deny re-login dies too; use `CheckRevocationEpoch` for password-change shapes); claim-derived keys can only ever add denial for the token's own presenter, never grant access |
| `CheckRevocationEpoch` | `false` | opt-in session revocation: the same derived subject keys are looked up in the registered `ISubjectRevocationEpochStore` and a token whose `iat` is at or before the epoch is rejected — password-change/disable/logout-everywhere semantics where post-epoch re-login lives; requires `DenylistSubjectClaimType` and the epoch store registered — fails closed at registration and per request |

## Boundaries

Two key-source families, mutually exclusive per scheme: **asymmetric** (static JWKS or OIDC metadata — RS256 by default, exact `kid` and algorithm matching, rejects JWK private/symmetric-key params and undefined extension members; ML-DSA AKP keys require explicit `AllowedAsymmetricAlgorithms` opt-in) and **symmetric** (`SymmetricKey` — HS256 only, min 256-bit, optional `SymmetricKeyId` enforcement for shared-secret issuers). No algorithm fallback in either mode. Direct `RsaSecurityKey` candidates must export a valid public half and are rejected when private fields export successfully; because .NET cannot reliably distinguish a public-only RSA object from a non-exportable private provider key when private export throws, issuers/metadata pipelines must still publish public-only key material rather than relying on this defensive filter. The adapter only validates tokens — subject resolution, tenant interpretation, and permission checks are separate host layers. Full reference: [PubSoft.Authentication.Jwt](../../security/PubSoft.Authentication.Jwt/README.md).

Registration also contributes startup diagnostics: `jwt-asymmetric-algorithms` records the exact asymmetric allow-list, and `jwt-mldsa-platform` reports the runtime `MLDsa.IsSupported` probe whenever ML-DSA is enabled. Dual AuthServer registration contributes the corresponding `jwt-authserver-algorithms` and `jwt-authserver-mldsa-platform` entries; `jwt-authserver-audience` warns only when the host has explicitly chosen `AllowUnvalidatedAudience`. The platform entries are positive evidence for rollout/rollback validation; unsupported ML-DSA configuration still fails closed at registration.

## Dual JWT (local HS256 + remote AuthServer JWKS)

`AddPubSoftDualJwtAuthentication(configuration)` registers a second, legacy-style pair of schemes: bearer tokens whose `alg` header is in the AuthServer allow-list are forwarded to `AuthServerJwks`, everything else validates against the local `Jwt:` settings.

| Section | Keys | Behavior |
|---|---|---|
| `Jwt:` | `Issuer`, `Audience`, `SecretKey`, `SymmetricKeyId`, `NameClaimType`, `RoleClaimType`, `CheckDenylist`, `DenylistCheckJti`, `DenylistSubjectClaimType`, `DenylistSubjectKeyPrefix`, `CheckRevocationEpoch` | local HS256 bearer — issuer/audience/lifetime/key validated, algorithm pinned to HS256 |

`SecretKey` follows the shared configuration-encoding contract (`JwtSigning.ResolveSymmetricKeyBytes`): a `base64:` prefix decodes the remainder as Base64 key material — the lossless shape for full-entropy binary keys — while a bare value is the raw UTF-8 key text itself. Machine-token signing (`PubSoft.Tokens`) resolves the same contract, so one logical shared secret configures identically on the validation and signing sides; passing the same value through both is correct wiring.

For the migration matrix, rollout order, and public golden vectors, see [Machine-token symmetric-key migration](../../../docs/machine-token-key-migration.md).
| `AuthServer:` | `Issuer`, `JwksUri`, `Audience`, `AllowUnvalidatedAudience`, `CacheMinutes`, `FetchTimeoutSeconds`, `FailureCacheSeconds`, `AllowInsecureJwksUri`, `AllowedAlgorithms`, `NameClaimType`, `RoleClaimType`, `CheckDenylist`, `DenylistCheckJti`, `DenylistSubjectClaimType`, `DenylistSubjectKeyPrefix`, `CheckRevocationEpoch` | remote-JWKS `AuthServerJwks` scheme — RS256 by default; ML-DSA algorithms only when explicitly listed |

- Inbound claim remapping is disabled on both schemes, so `sub`, tenant, and issuer-specific claims keep their exact wire names — nothing is rewritten to or from the legacy .NET long-URI dialect. Principal presentation is an exact-match contract, not per-token dialect inference: `Identity.Name` reads only the configured `NameClaimType` and `IsInRole`/`[Authorize(Roles=...)]` reads only the configured `RoleClaimType` (multi-valued claims, including JSON arrays, contribute every element). Both default to the legacy dual-path `name`/`role` claims — unlike the ordinary bearer adapter, which defaults to `sub` — because this pair exists for legacy interop. Claims such as `roles`, `unique_name`, or the long .NET URIs are preserved as data but are **not** treated as aliases: an issuer that emits application roles under `roles` requires `RoleClaimType = "roles"` on that scheme, and subject/tenant resolution must be configured against the exact wire claim names. `name` is a display claim, not a stable identity — never key accounts, audit attribution, or authorization decisions on it.
- Local registration validates `Jwt:Issuer`/`Jwt:Audience` at startup and fails the host when either is missing, empty, or contains control characters — a misconfigured host throws at boot instead of rejecting every local token with an unattributed 401 at runtime.
- `Jwt:SymmetricKeyId` pins the shared symmetric key: when set, a token whose header carries a different `kid` is rejected even with a valid signature — the rotation-ready posture. When empty, the legacy posture ignores the header (a single key has no selection ambiguity) and the `jwt-local-symmetric-key-id` startup warning states so. Either way a token without a `kid` header still resolves the single key — pinning constrains declared key ids, it does not make the header mandatory. Per-client keys resolved through `IClientSigningKeyProvider` keep `cid` as the selection input and `kid` stays informational for them, but the cid-less fallback to the shared key applies the same pinning semantics — pinning is a property of the key, not of the resolution mode. Rotation under pinning is a deliberate operational sequence, because a single-key resolver cannot overlap two keys: (1) remove `SymmetricKeyId` and redeploy - the posture drops to kid-ignoring and the startup warning states so; (2) rotate the secret on the issuer and all validators to the new key material, then pin the new `SymmetricKeyId` and redeploy. Tokens minted before step 2 stay valid through the unpinned window and the window itself is explicitly observable through the startup diagnostic - the honest cost of single-key resolution. If that window is unacceptable, per-client keys through `IClientSigningKeyProvider` rotate independently per `cid` without it.
- `Jwt:CheckDenylist`/`AuthServer:CheckDenylist` opt each scheme into revocation: after signature validation, the raw token hash (SHA-256 — the token itself is never stored) is checked against the registered `ITokenDenylist` on every request, so revoked-but-unexpired tokens stop passing. Registration fails closed without a registered `ITokenDenylist`; the per-request check fails closed when the denylist cannot be resolved. The check costs one store round-trip per validated token — deliberate, and the reason it is opt-in. The token hash alone expresses single-token revocation only; two opt-in key families cover the wider shapes: `DenylistCheckJti` checks every raw `jti` value (per-issuance revocation), and a non-empty `DenylistSubjectClaimType` checks `DenylistSubjectKeyPrefix` + value (default prefix `sub:`) for every value of that exact wire claim — whole-subject revocation, where denying `sub:42` once rejects even never-before-seen tokens of that subject. Key namespaces are caller-chosen conventions: pick one prefix scheme per deployment and use it consistently on the deny and check sides. Claim-derived keys can only ever add denial for the token's own presenter, never grant access — a forged claim value is self-denial at worst.
- `Jwt:CheckRevocationEpoch`/`AuthServer:CheckRevocationEpoch` opt each scheme into session revocation: after signature validation, every subject key derived through the same `DenylistSubjectClaimType`/prefix family is looked up in the registered `ISubjectRevocationEpochStore`, and a token whose `iat` is at or before the stored epoch is rejected while post-epoch tokens — the re-login — pass. This is the password-change/disable/logout-everywhere shape; the denylist's subject keys are permanent bans and must never serve it. `CheckRevocationEpoch` requires `DenylistSubjectClaimType` (the epoch is keyed by the same derived family) and fails closed at registration without a registered store. A token with no parseable `iat` cannot prove it is post-epoch and is rejected whenever an epoch exists for its subject. `iat` is owned by minting: `JwtSigning.CreateAccessToken` always emits it as an RFC 7519 NumericDate. Pair every epoch write with refresh-family revocation (`RefreshTokenFamilyService.RevokeSubjectAsync`) or pre-epoch refresh chains keep minting post-epoch access tokens and defeat the epoch.
- `JwksUri` must be an absolute https URI without user info or a fragment; loopback hosts are permitted for development, other plaintext endpoints require `AllowInsecureJwksUri = true`. Query strings are preserved when a complete `.json` endpoint is configured or when `.well-known/jwks.json` is derived from a base URI. `CacheMinutes` must be positive. Both are validated at registration and fail startup.
- Remote AuthServer JWKS responses are capped at 256 KiB and 64 keys before per-key validation; duplicate key ids fail closed. Caller cancellation is propagated rather than converted into a JWKS miss, and fetch-failure logs redact query/user-info/fragment material. Fetches are single-flight (concurrent resolvers collapse into one outbound request), bounded by `FetchTimeoutSeconds` (default 10 s) so a hung endpoint cannot pin validation threads, and failed fetches are negative-cached for `FailureCacheSeconds` (default 30 s; 0 disables) — while the negative entry holds, resolution fails closed as "no keys" without re-hitting the endpoint once per presented token. Because fetch failure and a genuine empty key set intentionally resolve identically, endpoint-health alerting should key on the `pubsoft.authentication.jwt.jwks.fetch_failures` counter (meter `PubSoft.Authentication.Jwt.AspNetCore`) or the redacted warning logs rather than on resolution outcomes.
- Token routing uses the signed JWT header `alg`: configured asymmetric AuthServer algorithms go to the remote-JWKS scheme; everything else remains on the local symmetric scheme. HS256 is never used as an asymmetric fallback.
- Resolved keys live only for the JWKS set's `CacheMinutes` TTL — once the cached set expires and a `kid` is absent from JWKS, tokens signed by it are rejected. An empty JWKS response is cached for the TTL too, so removal responses hold and empty sets are not refetched per token.
- `Audience` is required on `AuthServer:` and the scheme validates it exactly. The only escape hatch is the explicit dangerous opt-in `AuthServer:AllowUnvalidatedAudience = true`, which disables `aud` validation and also accepts tokens the issuer minted for other APIs.
- `JwksKeyProvider` resolves through the host container when `JwtBearerOptions` are created. It keeps `IHttpClientFactory` rather than a singleton-captured `HttpClient` and creates the named `JwksKeyProvider` client only on cache misses, so DNS/handler rotation follows the factory lifetime.

## Hosted JWKS Endpoint

Issuer hosts publish their key ring's public parameters with one mapping:

```csharp
builder.Services.AddPubSoftJwtIssuerKeyRing(builder.Configuration);
var app = builder.Build();
app.MapPubSoftJwks(); // serves GET /.well-known/jwks.json
```

The document is serialized once at map time — rollover takes effect on redeploy of the ring configuration. Mapping without a registered `IJwtIssuerKeyRing` throws at startup. Mapping also writes a startup log with the public key count and distinct published algorithms, making AKP rollout visible without exposing key material. The endpoint is anonymous by design and never emits private JWK parameters. `cacheMaxAgeSeconds` (default 60, range 0–86400) sets the response `Cache-Control` max-age; keep it short enough that consumers pick up rotated keys promptly.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.AspNetCore.Builder`: `JwksEndpointRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `DualJwtAuthenticationExtensions` `JwtBearerAuthenticationExtensions`
- `PubSoft.Authentication.Jwt.AspNetCore`: `DualJwtOptions` `JwksKeyProvider` `JwksOptions` `JwtPostureStartupDiagnostics` `PubSoftJwtBearerOptions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftDualJwtAuthentication` |
| `AddPubSoftJwtBearer` |
| `MapPubSoftJwks` |

**(options & records)**

`AllowedAlgorithms`, `AllowedAsymmetricAlgorithms`, `AllowInsecureJwksUri`, `AllowUnvalidatedAudience`, `Audience`, `BackchannelTimeout`, `CacheMinutes`, `CheckDenylist`, `CheckRevocationEpoch`, `ClientIdClaimType`, `ClockSkew`, `DenylistCheckJti`, `DenylistSubjectClaimType`, `DenylistSubjectKeyPrefix`, `FailureCacheSeconds`, `FetchTimeoutSeconds`, `Issuer`, `JwksJson`, `JwksUri`, `MetadataAddress`, `NameClaimType`, `RequireHttpsMetadata`, `RoleClaimType`, `SecretKey`, `SymmetricKey`, `SymmetricKeyId`

<!-- pubsoft:api-surface:end -->

