---
purpose: package-level hosting guide for PubSoft.Authentication.Jwt
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-25
---

# PubSoft.Authentication.Jwt

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Authentication.Jwt/README.zh-CN.md)


`PubSoft.Authentication.Jwt.AspNetCore` validates bearer tokens issued by a trusted identity provider. It does not issue tokens, store signing secrets, map identities to application users, choose tenants, or define authorization policies.

## Static Public JWKS

Use this mode when the host deploys the issuer's public signing keys as configuration. Keep issuer and audience values environment-specific; private signing keys belong only to the issuer.

```csharp
using Microsoft.AspNetCore.Authentication.JwtBearer;

var issuer = builder.Configuration["Authentication:Issuer"]
    ?? throw new InvalidOperationException("Authentication:Issuer is required.");
var audience = builder.Configuration["Authentication:Audience"]
    ?? throw new InvalidOperationException("Authentication:Audience is required.");
var publicJwks = builder.Configuration["Authentication:PublicJwks"]
    ?? throw new InvalidOperationException("Authentication:PublicJwks is required.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = issuer;
        options.Audience = audience;
        options.JwksJson = publicJwks;
    });
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
```

## Remote OIDC Metadata

Choose remote metadata instead of `JwksJson` when the issuer publishes an OpenID Connect discovery document. The metadata document's issuer must exactly match `Issuer`.

```csharp
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = issuer;
        options.Audience = audience;
        options.MetadataAddress = "https://identity.example/.well-known/openid-configuration";
        options.BackchannelTimeout = TimeSpan.FromSeconds(15);
    });
```

Remote metadata requires HTTPS by default. Disabling `RequireHttpsMetadata` permits HTTP metadata and should be limited to isolated development environments. Metadata retrieval uses JwtBearer's configuration manager, including its cache and refresh-on-unknown-key behavior. Ensure the host's network policy allows only the intended identity provider endpoints.

## Local Signing and Validation

`PubSoft.Authentication.Jwt` also provides issuer-side primitives independent of the bearer adapter:

```csharp
// Asymmetric (RS256 by default)
using var key = JwtSigning.CreateRsaKey("key-1");
var token = JwtSigning.CreateAccessToken(key, issuer, audience, claims, TimeSpan.FromMinutes(30));
var parsed = JwtSigning.ValidateAccessToken(token, issuer, audience, key);
var jwks = JwtSigning.ExportJwks(key);

// Explicit post-quantum opt-in (ML-DSA-65 / AKP JWKS)
// using var pqKey = JwtSigning.CreateMlDsaKey("pq-key-1");
// var pqToken = JwtSigning.CreateAccessToken(pqKey, issuer, audience, claims, TimeSpan.FromMinutes(30));
// var pqJwks = JwtSigning.ExportJwks(pqKey);

// Symmetric (HS256) — explicit choice, never a fallback
using var sym = JwtSigning.CreateSymmetricKey("sym-1");
var hsToken = JwtSigning.CreateAccessToken(sym, issuer, audience, claims, TimeSpan.FromMinutes(30));
var hsParsed = JwtSigning.ValidateAccessToken(hsToken, issuer, audience, sym);
// or resolve by kid from a key set:
// JwtSigning.ValidateAccessToken(hsToken, issuer, audience, keyA, keyB, keyC);
```

`SymmetricSigningKeyMaterial` requires at least 256 bits of key material (`CreateSymmetricKey` generates a random 256–1024-bit key; `ImportSymmetricKey` accepts bytes or text). The signing algorithm is fixed by the selected key material — RSA emits/accepts only RS256, ML-DSA keys emit/accept only their exact `ML-DSA-44/65/87` algorithm, and symmetric material only HS256 — so an asymmetric endpoint cannot be downgraded to an HS256 token or vice versa. Validation enforces exact issuer, audience, lifetime, and `kid`; there is no automatic algorithm fallback and no key rollover guessing. `ValidateAccessToken` exposes a scalar-claim profile: a token containing duplicate JSON object members or materializing multi-valued claim types is rejected rather than silently collapsing values. Derivation of shared secrets (master/client key hierarchies) is a host responsibility.

`CreateAccessToken` emits claim keys exactly as supplied; it does not apply the legacy .NET outbound claim-type mappings. Use exact wire names (for example `name` and `role`) rather than `ClaimTypes.*` unless the long-URI dialect is the intended token contract, and keep validation plus subject mapping aligned with that contract.

### Client Assertions

`ClientAssertion.Sign` mints a `private_key_jwt`-shape asymmetric JWT using the exact algorithm of the supplied public-key material (RS256 or an explicitly selected ML-DSA parameter set) (`iss`=`sub`=client id, audience-bound, unique `jti`, lifetime ≤ 5 minutes) for callers authenticating to services that verify assertions. Server-side, the host resolves each client's **public** key through `IClientAssertionKeyProvider` — the registry stores public keys only, so a leaked registry cannot mint assertions. Additional assertion claims are client-self-asserted input the built-in verifier does not understand; they are ignored rather than copied into the machine principal as attributes. Providers return an immutable `ClientAssertionPublicKey` snapshot containing a strictly validated public RSA or AKP JWK (private or symmetric key material and undefined extension members are rejected); verifiers materialize and dispose their own key objects per verification, so no disposable state crosses the boundary. See `PubSoft.AspNetCore` for the verifier.

`AddPubSoftJwksClientAssertionKeyProvider` is the built-in `IClientAssertionKeyProvider` implementation: a host-injected `FetchJwks` delegate returns each client's JWKS document (RFC 7517), public RSA/AKP signing keys are cached per client id (`CacheDuration`, default 5 min), misses are negatively cached (`MissCacheDuration`, default 1 min), and expired sets are never served stale — a rotated-out key must stop verifying. Fetched documents are byte-limited before JSON parsing by `MaxDocumentBytes` (default 256 KiB), then limited by `MaxKeysPerDocument` before key import; hosts should also bound bytes while reading the registry response because the delegate returns an already-materialized string. Cached sets are immutable public-parameter snapshots handed out as private copies (a refresh can never dispose a key mid-verification), and the cache is strictly bounded by `MaxCacheEntries` (default 1024) — insertion and eviction run under one gate so concurrent lookups cannot overshoot it — so probing unique client ids cannot grow memory without limit. Fetch/parse failure and a genuine empty key set intentionally have the same fail-closed lookup result; because `FetchJwks` owns the transport, the host must emit registry-availability logs/metrics there rather than inferring endpoint health from assertion rejections.

### Issuer Key Ring

Hosts that issue tokens register a configuration-bound ring instead of passing key material around:

```csharp
builder.Services.AddPubSoftJwtIssuerKeyRing(builder.Configuration);
// Jwt:IssuerKeys:ActiveKeyId = "key-2"
// Jwt:IssuerKeys:Keys:key-1 / Keys:key-2 -> RSA private key PEM values
// Optional ML-DSA entries:
// Jwt:IssuerKeys:MlDsaKeys:pq-1:Algorithm = "ML-DSA-65"
// Jwt:IssuerKeys:MlDsaKeys:pq-1:PrivateSeedBase64 = "<32-byte seed, standard base64>"
```

`IJwtIssuerKeyRing` exposes `ActiveKey` for issuance (`JwtSigning.CreateAccessToken(ring.ActiveKey, ...)`) and `PublishedKeys` for `JwtSigning.ExportJwks` and multi-key validation. Registration fails closed on an empty ring, an active key id that does not match exactly one key using ordinal comparison, malformed PEM/seed material, keys below 2048 bits, unsupported ML-DSA parameter sets, duplicate key ids across RSA and ML-DSA entries, or a platform without ML-DSA support. Every configured key is published — keep retiring keys until their issued tokens expire, then remove them. The ring performs no scheduled rotation; generating and rolling PEM material is a host operations concern.

## Validation and Claims

The adapter requires a signed token with an expiration and validates exact issuer, audience, lifetime, and signing key. It accepts RSA keys of at least 2048 bits and RS256 tokens by default. ML-DSA-44/65/87 AKP keys are supported only when the host explicitly allows the exact algorithm; validation selects exactly one key by `kid` and algorithm, rejects private/symmetric JWK key material and undefined extension members, and does not fall back to another key or algorithm family. Static JWKS is limited to 256 KiB and 1-64 unique public signing keys. ML-DSA requires .NET 10 on a platform with OpenSSL 3.5+ (or an equivalent OS crypto provider); key creation fails closed when the platform does not support it.

Inbound claim mapping is disabled. The default name claim is `sub` and default role claim is `role`; hosts may set `NameClaimType` and `RoleClaimType` to match their issuer. These settings only define how claims are surfaced by the principal. The adapter does not create authorization policies, interpret tenant claims, or authorize a tenant switch. Configure authorization and trusted tenant selection separately in the host.

The default clock skew is five seconds and can be configured from zero through five minutes. The remote metadata backchannel timeout defaults to 15 seconds and must be no more than two minutes. Static JWKS is parsed when authentication is configured; deploy updated public keys through host configuration rollout. Remote OIDC mode uses the framework configuration manager to refresh metadata when an unknown key is encountered.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `JwksClientAssertionKeyServiceCollectionExtensions` `JwtIssuerKeyRingServiceCollectionExtensions`
- `PubSoft.Authentication.Jwt`: `ClientAssertion` `ClientAssertionPublicKey` `ConfigJwtIssuerKeyRing` `IClientAssertionKeyProvider` `IClientSigningKeyProvider` `IJwtIssuerKeyRing` `IJwtPublicSigningKeyMaterial` `IJwtSigningKeyMaterial` `JwksClientAssertionKeyOptions` `JwksClientAssertionKeyProvider` `JwtIssuerKeyRingOptions` `JwtIssuerMlDsaKeyOptions` `JwtJwksDocument` `JwtJwksKey` `JwtSigning` `MlDsaSigningKeyMaterial` `RefreshTokenGenerator` `RsaSigningKeyMaterial` `SymmetricSigningKeyMaterial`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftJwksClientAssertionKeyProvider` |
| `AddPubSoftJwtIssuerKeyRing` |

**(options & records)**

`ActiveKeyId`, `Algorithm`, `CacheDuration`, `FetchJwks`, `MaxCacheEntries`, `MaxDocumentBytes`, `MaxKeysPerDocument`, `MissCacheDuration`, `MlDsaKeys`, `PrivateSeedBase64`

<!-- pubsoft:api-surface:end -->

## Verification

Run the focused bearer tests with:

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~JwtBearerAuthenticationTests
```

These tests cover static and remote keys, exact key selection, claim-name preservation, private-key rejection, HTTPS defaults, metadata recovery, and cancellation. They do not validate the issuer's key-management process or the host's application authorization rules.