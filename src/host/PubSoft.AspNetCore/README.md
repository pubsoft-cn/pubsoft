---
purpose: package-level hosting guide for PubSoft.AspNetCore
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.AspNetCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/host/PubSoft.AspNetCore/README.zh-CN.md)


`PubSoft.AspNetCore` contains opt-in middleware and endpoint helpers that adapt the framework-neutral PubSoft packages to ASP.NET Core. Nothing is enabled automatically. The host remains responsible for authentication/authorization policy, trusted proxy configuration, secret storage, and middleware order.

## Client assertions

When `ClientCredentialOptions.ClientAssertionHeader` (default `X-Client-Assertion`) is present, evaluation takes the bearer-assertion path — highest precedence over signed and plaintext modes. The registered `IClientAssertionVerifier` receives `(clientId, assertion)`; without one, requests carrying the header fail closed with 401. `AddPubSoftJwtClientAssertionVerifier` wires the built-in RS256 `private_key_jwt`-shape verifier: `iss`=`sub`=client id, exact `Audience`, bounded lifetime (≤15 min), and `jti` replay rejection through `INonceStore` (process-local fallback — register a shared store for multi-instance). Client public keys resolve via the host's `IClientAssertionKeyProvider`; the registry stores public keys only, so a leaked registry cannot mint credentials. The assertion is a bearer credential — it does not bind the request body, so TLS is required. Additional assertion claims are authentication input the verifier does not understand; they are ignored rather than becoming self-asserted machine-principal attributes.

## Signed client credentials

When `ClientCredentialOptions.SignatureHeader` (default `X-Signature`) is present, evaluation moves to the host-registered `IClientSignatureVerifier` — the verifier receives a `ClientSignatureRequest` (client id, signature, timestamp, nonce, method, path, query, body-stream) and owns the signing protocol end to end. Without a registered verifier signed requests fail closed with 401; unsigned requests keep the plaintext `IClientCredentialVerifier` path (403 when missing).

## Exception Handling and Security Headers

Register exception handling early so it wraps downstream middleware and endpoints:

```csharp
using PubSoft.AspNetCore;

app.UsePubSoftExceptionHandling();
app.UsePubSoftSecurityHeaders(new SecurityHeadersOptions
{
    ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'",
    StrictTransportSecurity = "max-age=31536000; includeSubDomains"
});
```

The exception middleware maps `DomainException` and argument errors to 400 (`DomainException.StatusCode` may declare another 4xx, e.g. 409 for conflicts — non-4xx values fall back to 400), authorization exceptions to 401, and unexpected errors to a generic 500 in production. Only `DomainException.Message` is part of the client contract: keep it user-facing and never concatenate SQL, paths, field internals, credentials, or other implementation detail into it. Framework exception messages are not a contract and are replaced with generic category text. It does not rewrite caller cancellation or exceptions after response headers have started. Development responses may include exception detail/stack trace; do not expose development mode publicly. Security header values reject CR/LF. HSTS is emitted only for HTTPS requests by default; configure forwarded headers before these middleware when TLS terminates at a trusted proxy, and do not enable HSTS blindly for development.

## Request Finalization and Audit

The scoped save coordinator can run host-registered callbacks before a successful response starts:

```csharp
services.AddPubSoftRequestSaveChanges();
```

One call wires service and middleware: `Add*` registers an `IStartupFilter` that auto-mounts the middleware at the head of the pipeline, so the feature cannot be forgotten in `Configure`. Call `app.UsePubSoftRequestSaveChanges()` when you need explicit ordering — the explicit mount then takes precedence and the auto-mounted instance passes requests through, so the middleware still runs exactly once per request, at the position you chose. The explicit call warns at registration time when the service registration is missing.

The middleware discovers every DI registration implementing `IPubSoftSaveParticipant` and saves each once before a successful response starts; `PubSoftDbContext` and `PubSoftUnitOfWork<T>` implement the contract, and `AddPubSoftSaveParticipant<T>`/`AddPubSoftRequestUnitOfWork<T>` register custom participants. Explicit callbacks registered through the scoped `PubSoftRequestSaveChanges` service still run. Saves run sequentially and at most once, only for responses below 400. Multiple saves are not an atomic transaction; a later failure can follow an earlier successful save.

Audit finalization is also opt-in and requires the host's audit scope and sink registrations. Auto-mount with `AddPubSoftAudit`, or call `UsePubSoftAudit` for explicit ordering — an explicit mount wins over the auto-mounted instance (which then passes requests through). A parameterless `UsePubSoftAudit()` inherits the options configured through `AddPubSoftAudit`; pass an explicit `AuditMiddlewareOptions` only when the explicit mount genuinely needs different capture flags:

```csharp
services.AddPubSoftAudit(options =>
{
    options.CaptureClientIp = false;
    options.CaptureUserAgent = false;
    options.CaptureActor = false;
});
```

```csharp
app.UsePubSoftAudit(new AuditMiddlewareOptions
{
    CaptureClientIp = false,
    CaptureUserAgent = false,
    CaptureActor = false
});
```

Both paths run the same registration check at pipeline build time: mounting the middleware without `IAuditScope`/`IAuditSnapshotSink` logs a startup warning naming the missing services instead of silently auditing nothing.

Client IP and actor are captured again while the pipeline unwinds, immediately before the snapshot is written. The auto-mounted head instance therefore records values populated by downstream forwarded-header and authentication middleware instead of freezing the pre-processing values.

Every snapshot carries the ambient W3C `Activity` trace id when one exists. `HttpContext.TraceIdentifier` is captured separately as `CorrelationId`; it is not a `TraceId` fallback. Neither value needs opt-in, and together they correlate audit rows with distributed traces, request logs, and CDC event streams.

`UsePubSoftCorrelationId` resolves the inbound `traceparent` (trace id **and** caller span id), echoes the id on the response, and publishes an ambient fallback triple for non-HTTP flows. `CorrelationPropagationHandler` stamps outbound HTTP with `00-{traceId}-{spanId}-{flags}` taken from `Activity.Current` — the ASP.NET server span — so every downstream `psid` points at a span this service actually emitted; the ambient triple is only the fallback when no W3C activity exists. Pair with `PubSoft.Tracing` to persist the span docs these ids join on.

IP, user-agent, and actor capture are disabled by default. Enable them only after reviewing privacy, proxy, identity, and retention requirements. The host supplies actor mapping through `IAuditActorAccessor`; this adapter does not interpret claims. Audit sink failures are logged and do not replace the application response.

### Body capture

`CaptureRequestBody`/`CaptureResponseBody` (both default off) attach redacted, length-capped body excerpts to the audit row — the difference between knowing a request happened and knowing what it carried. The discipline is fixed and non-optional once enabled:

- **Eligibility** — only textual content is captured: `application/json` (including `+json` media types), `text/*`, or a missing content type. Binary payloads and compressed responses (any `Content-Encoding`) are skipped rather than stored as noise.
- **Suppression** — paths matching `SensitivePathPatterns` (login/token/credential-shaped endpoints) never contribute bodies at all; the row stores the suppression marker instead. A login response carries session credentials whose leak surface equals a password, so suppression is wholesale rather than field-level.
- **Redaction** — captured JSON passes through field-level redaction (`SensitiveBodyFields`, case-insensitive, any depth) before storage. Redaction runs before truncation, and unparseable fragments — a body cut mid-stream — fall back to pattern-based redaction so partial JSON cannot leak credentials either. Non-JSON text is stored verbatim: field redaction is only meaningful for structured content, and path suppression is the defense for endpoints exchanging credentials in other shapes.
- **Bounds** — excerpts cap at `MaxCapturedBodyLength` characters (default 8192) with a truncation marker. Response capture uses a bounded tee stream: bytes pass through untouched, memory never grows with response size, and streaming responses are unaffected.

Capture is best-effort: a failed excerpt never breaks the business request or the audit row. The middleware reads the request body through buffering and rewinds it, so downstream model binding observes an untouched stream.

### Which requests produce rows

Not every request becomes an audit row — the suppression discipline is deliberate noise control:

| request shape | row? |
| --- | --- |
| failure (exception, 4xx/5xx) | always |
| entity changes captured, or `SetBusiness` semantics declared | always |
| success without evidence, GET | only when `AuditGetRequests` |
| success without evidence, non-GET | never — unless the endpoint opts in |

The last row is the RPC escape hatch. The suppression assumes non-GET implies mutation intent; RPC-style hosts break it — `POST /export`, `POST /trigger-x` are operations whose evidence does not live in the EF tracker. Such endpoints declare coverage declaratively:

```csharp
// controller action
[AuditRowRequired]
public async Task<IActionResult> Export() { ... }

// minimal API
app.MapPost("/api/search", Handler).RequireAuditRow();
```

`ExcludedPathPrefixes` is the noise-control counterpart: paths under any listed prefix bypass capture and never finalize a row — health probes and metrics scrapes are not forensic evidence. The scope still initializes on excluded paths, so endpoint helpers calling scope methods meet no behavioral cliff; configure business prefixes with care regardless.

Audit rows record request facts, not exception messages — `FailureCode` is a category (`Http500`), deliberately not a stack trace. Audit is not an error log; pair with tracing through the shared `TraceId`. Query rows through `AuditLogQueryService` — remember the tenant fail-closed posture: without an ambient tenant, cross-tenant reads need the explicit `IncludeAllTenants` opt-in.

## HMAC Request Validation

Register a secret resolver and HMAC validation, then place the middleware before protected endpoints:

```csharp
services.AddScoped<IAppSecretResolver, SecretManagerAppSecretResolver>();
services.AddPubSoftHmacValidation(
    options =>
    {
        options.RequireBodyHash = true;
        options.MaximumBodyBytes = 1_048_576;
        options.ExcludedPathPrefixes = ["/health"];
    },
    signature => signature.MaxTimestampSkewSeconds = 300);

app.UsePubSoftHmacValidation();
```

The request uses one each of `X-App-Id`, `X-Signature`, `X-Timestamp`, and `X-Nonce`. The HMAC-SHA256 signature covers the HTTP method, `Request.Path` concatenated with the raw `Request.QueryString` (leading `?` included; empty when absent), timestamp, nonce, and optionally the lowercase SHA-256 body hash, separated by newlines. Clients must sign the query exactly as sent — proxies or clients that reorder, re-encode, or re-separate parameters change the signed string and fail validation. The middleware rejects missing/ambiguous headers, invalid signatures, expired timestamps, and nonce replays. Body hashing buffers the request and enforces `MaximumBodyBytes` (default 1 MiB, maximum 16 MiB), then rewinds it for downstream code.

`AddPubSoftHmacValidation` defaults to `MemoryNonceStore`, which only prevents replay within one process. Multi-instance production deployments need a reviewed atomic shared `INonceStore`; secret resolution must use an approved secret manager. Excluded paths bypass signature validation, so keep the list narrow and explicit. The middleware returns 503 when secret resolution is unavailable and does not expose the secret.

## Forwarded Headers

`RemoteIpAddress` is the canonical client-IP source across the stack; components must not read raw `X-Forwarded-For` themselves. Behind a reverse proxy, insert forwarded-header processing once, before any IP consumer:

```csharp
app.UsePubSoftForwardedHeaders(options =>
{
    // Default: trust the platform defaults (loopback peers) only.
    // Pin the proxy peer set when the backend is directly reachable:
    // options.KnownProxies.Add("10.0.0.1");
    // options.KnownNetworks.Add("172.16.0.0/12");
    // X-Real-IP-only proxies (no X-Forwarded-For):
    // options.RealIp = true;
    // Only when the socket is exclusively reachable from the proxy
    // (loopback-bound port / private network):
    // options.TrustAnyProxy = true;
});
app.UsePubSoftRateLimiting();
```

`TrustAnyProxy` on a directly reachable backend lets any client spoof its source IP — rate-limit evasion and audit poisoning. `RealIp = true` applies `X-Real-IP` when no `X-Forwarded-For` is present and the socket peer is trusted; it is off by default and rejected by `AddPubSoftForwardedHeaders` because the platform `ForwardedHeadersOptions` cannot express it. Malformed `KnownProxies`/`KnownNetworks` entries fail startup instead of being silently dropped. `AddPubSoftForwardedHeaders` is the service-side counterpart registering `ForwardedHeadersOptions` for hosts that call `UseForwardedHeaders()` themselves. `ProxyDeploymentDiagnostics.HasUnprocessedForwardedHeaders` detects the misconfiguration at runtime (private socket peer + public advertised client): both rate-limiting middlewares emit a one-time warning naming the missing call.

## IP Rate Limiting and Health Endpoint

The rate-limiting adapter is a bounded, process-local sliding-window limiter keyed only by normalized `HttpContext.Connection.RemoteIpAddress`:

```csharp
services.AddPubSoftRateLimiting(options =>
{
    options.RequestsPerWindow = 100;
    options.WindowSize = TimeSpan.FromMinutes(1);
    options.MaxIdentifiers = 100_000;
});

app.UseForwardedHeaders(); // Configure ForwardedHeadersOptions with trusted proxies/networks.
app.UsePubSoftRateLimiting();
```

It does not read `X-Forwarded-For` itself; forwarded-header processing must be configured for trusted proxies before rate limiting. `IpNormalizer.GetRemoteIp` follows the same rule: it normalizes the already processed `Connection.RemoteIpAddress` and never interprets raw forwarding headers. Missing remote IP and exhausted identifier capacity fail closed. The weighted sliding-window approximation decays prior-frame usage gradually instead of resetting to an empty burst-friendly bucket. The limiter is not a cluster-wide quota and currently rejects user-ID mode in this adapter.

For route-specific quotas, register one or more named policies and opt into the policy middleware instead:

```csharp
services.AddPubSoftRateLimitPolicy(options =>
{
    options.Name = "login-failures";
    options.RequestsPerWindow = 10;
    options.WindowSize = TimeSpan.FromMinutes(5);
    options.CountFailuresOnly = true;
    options.AppliesTo = context => context.Request.Path.StartsWithSegments("/api/login");
    options.IdentifierSelector = context =>
        IpNormalizer.Normalize(context.Connection.RemoteIpAddress?.ToString());
});

app.UsePubSoftRateLimitPolicies();
```

Policies stack when more than one matches a request. The default identifier is the normalized transport remote IP; custom selectors are host code and must use a trusted identity or proxy-processed value, never an unvalidated forwarded/client header. Failure-only policies check the existing count before the endpoint and record the response when the downstream pipeline returns or throws. Simultaneous in-flight failures may all pass before their counts are committed, so this is abuse throttling rather than a strict concurrency limit. Both middleware variants are process-local; use a reviewed distributed quota provider for cluster-wide enforcement. Hosts must define route categories and decide whether 4xx/5xx, 404, or particular authentication failures count — `IsFailureResponse` receives `(HttpContext, statusCode)` so predicates can exclude e.g. 401s on requests that already carried credentials.

`AddPubSoftGatewayRateLimiting(configuration)` presets a stacked policy set for a host sitting behind a front gateway — login/validate/OAuth buckets, failure-only counters, 404 limiting and a default per-endpoint quota — and also rewrites the forwarded-header trust surface. `X-Client-Id` (or a `Basic` auth username) is unauthenticated input, so client-identity partitioning is hardened two ways: a per-IP cardinality bound (`MaxClientIdsPerIp` per `ClientIdWindowSeconds`; beyond the cap the request is bucketed by IP alone) and unconditional per-IP aggregate ceilings (`ValidatePerIpPermitLimit`, `OAuthPerIpPermitLimit`) that bound total requests from one address regardless of claimed client IDs. When `TrustedProxies`/`TrustedNetworks` are configured, only listed peers may supply forwarded headers — malformed entries fail startup and `ForwardLimit` can bound the chain; when both are empty every peer is trusted, which is safe only when the backend socket is reachable exclusively through the edge gateway. Like the other limiters it is process-local, not a cluster-wide quota.

The 429 rejection body defaults to `{"error":"rate_limit_exceeded"}`; hosts with an API error envelope can override it once for both middlewares:

```csharp
services.AddPubSoftRateLimitRejection(context =>
    context.Response.WriteAsJsonAsync(new { code = 429, message = "rate limit exceeded" }));
```

For aggregate health, register `PubSoft.Monitoring` checks and its aggregator, then explicitly map `app.MapPubSoftHealthEndpoint()`. It returns only the overall status (`Unhealthy` is 503; `Healthy`/`Degraded` is 200). Apply endpoint authorization and rate limiting as required by the host.

## Development-Only Controllers

`AddPubSoftDevelopmentOnlyControllerConvention(environment)` is an opt-in MVC convention. Controllers marked with `[DevelopmentOnly]` are removed outside Development. It is not an authorization substitute; do not use it to protect non-controller endpoints or replace access control.

## MVC Permission Authorization

Register the MVC filter explicitly after adding controllers:

```csharp
services.AddControllers().AddPubSoftPermissionAuthorization();
```

The global filter enforces only explicit `[RequirePermission]`, `[RequireCustomPermission]`, or `[RequireExtPermission]` metadata on a controller/action. Each requirement must pass; unannotated actions continue unchanged. Missing resolved subject returns 401; tenant-context mismatch or missing grant returns 403. The host must register the trusted subject accessor, tenant context, permission definitions, and grant provider. `PermissionExemptAttribute`/`IAllowAnonymous` take precedence over requirement metadata on the same endpoint. This does not implement role/admin bypass or a general `[AllowAnonymous]` policy beyond that precedence; decide those semantics in the host before combining policies.

## Machine Client Credentials

`[RequireClientCredential]` marks endpoints accepting service-to-service credentials via `X-Client-Id`/`X-Client-Secret` headers. The host registers an `IClientCredentialVerifier` that resolves and validates the pair (the credential store is entirely host-defined). On success the filter attaches a machine principal (`client_id` + `caller_type` claims plus verifier-supplied claims), stores the verified client ID under `PubSoft.ClientCredential.ClientId`, and scopes the ambient tenant context when the verifier returns a tenant. Missing or invalid credentials return an undifferentiated 401; a marked endpoint without a registered verifier fails closed with 403. Set `RequireClientCredentialAttribute.AllowAuthenticatedUser` to also admit already-authenticated principals (default: machine credentials only).

```csharp
services.AddSingleton<IClientCredentialVerifier, MyClientVerifier>();
services.AddControllers().AddPubSoftClientCredentialAuthorization();  // MVC
// or minimal API: endpoint.AddPubSoftClientCredential()
```

Header names and claim types are configurable via `ClientCredentialOptions`. The tenant scope wraps the endpoint execution and is reverted afterward.

### Remote Verification

When the credential registry lives in another service, `AddPubSoftRemoteClientCredentialVerifier` forwards the pair over HTTP instead of resolving a local store:

```csharp
services.AddPubSoftRemoteClientCredentialVerifier(options =>
    options.Endpoint = new Uri("https://registry.example/validate-secret"));
```

Wire contract: `POST { "clientId", "clientSecret" }`; a 2xx body of `{ "success": true, "clientId", "tenantId"?, "claims"? }` verifies the pair. Any non-2xx response, malformed payload, timeout (bounded ≤ 15 s), or transport error fails closed. The endpoint must be https — loopback plaintext is permitted for development, other plaintext requires `AllowInsecureEndpoint`. `CacheMinutes` (0–60, default off) caches positive results per credential. When enabled, failures use the smaller of `NegativeCacheSeconds` (0–3600, default 60) and the positive TTL; zero disables negative-result caching while positive results remain cached. Enabling either cache delays propagation of registry-side revocations, rotations, or recovery from an outage by the applicable TTL. The secret still crosses the wire — prefer signed-credential or assertion modes where supported; this verifier exists to converge services onto a single credential source of truth.

## Binary Integrity Probe

Middle-layer packages compiled against PubSoft signatures can silently drift out of
sync when NuGet nearest-wins lifts PubSoft in the consumer process: the incompatibility
is invisible to the compiler and surfaces only as `MissingMethodException` at JIT time,
deep inside request paths. `ProbeBinaryIntegrity` force-JITs the implementation methods
behind critical contracts at startup, moving the failure to deployment time:

```csharp
// after building the host, before accepting traffic:
app.Services.ProbeBinaryIntegrity(typeof(IOutboxPublisher), typeof(IJobExecutor));
```

A mismatch throws `BinaryIntegrityException` listing every implementation that failed
compilation, so a broken middle layer fails the deployment in staging instead of
degrading into per-request warnings in production. Open generic methods cannot be
force-compiled without an instantiation and are skipped; probe only the contracts you
pass - probing is explicit opt-in, and unregistered contracts are a no-op.

## Controller Activation Check

Controllers live outside the service registry, so `ValidateOnBuild` never reaches their
constructor dependencies - a missing registration surfaces only when the controller is
first hit, or never for rarely-used endpoints. Register the activation check alongside
the startup validator and every controller is activated once inside the validation scope
at startup:

```csharp
builder.Services.AddPubSoftStartupValidation();
builder.Services.AddPubSoftControllerActivationCheck();
```

A missing dependency aborts startup naming the controller and the unresolved type.
Constructors must stay side-effect-free - they run once at startup. Hosts without MVC
registered are a no-op.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.AspNetCore.Builder`: `CorrelationIdMiddlewareExtensions` `DevelopmentOnlyEndpointRouteBuilderExtensions` `ExceptionHandlingMiddlewareExtensions` `HealthEndpointRouteBuilderExtensions` `MemberScopeMiddlewareExtensions` `PermissionEndpointFilterExtensions` `PubSoftModuleAspNetCoreExtensions` `SecurityHeadersMiddlewareExtensions` `StartupDiagnosticsRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `AuditActorServiceCollectionExtensions` `AuditMiddlewareExtensions` `ClientAssertionServiceCollectionExtensions` `ClientCredentialAuthorizationExtensions` `ControllerActivationServiceCollectionExtensions` `DevelopmentOnlyControllerConventionExtensions` `EncryptionDiagnosticsServiceCollectionExtensions` `GatewayRateLimitingExtensions` `HmacValidationServiceCollectionExtensions` `PermissionAuthorizationServiceCollectionExtensions` `PermissionMvcAuthorizationExtensions` `PrincipalSnapshotServiceCollectionExtensions` `PubSoftForwardedHeadersExtensions` `PubSoftRateLimitPolicyExtensions` `PubSoftRateLimitRejectionExtensions` `PubSoftRateLimitingExtensions` `PubSoftRequestSaveChangesExtensions` `PubSoftSecurityExtensions` `RemoteClientCredentialServiceCollectionExtensions` `ServiceDefaultsExtensions` `TenantContextServiceCollectionExtensions`
- `PubSoft.AspNetCore`: `AuditEndpointConventionExtensions` `AuditMiddleware` `AuditMiddlewareOptions` `AuditRowRequiredAttribute` `BinaryIntegrityException` `BinaryIntegrityProbe` `BinaryIntegrityProbeServiceCollectionExtensions` `CorrelationAmbient` `CorrelationIdMiddleware` `CorrelationIdOptions` `CorrelationPropagationHandler` `DevSurfaceGuard` `DevelopmentOnlyAttribute` `DevelopmentOnlyControllerConvention` `EncryptionDiagnosticsOptions` `EncryptionStartupDiagnostics` `ExceptionHandlingMiddleware` `GatewayRateLimitOptions` `GlobalExceptionHandler` `GlobalExceptionHandlerOptions` `HmacValidationMiddleware` `HmacValidationOptions` `HttpContextTenantContext` `HttpContextTenantOptions` `IAppSecretResolver` `IpNormalizer` `MemberScopeMiddleware` `NonceStoreStartupDiagnostics` `ProxyDeploymentDiagnostics` `PubSoftApplicationService` `PubSoftController` `PubSoftControllerBase` `PubSoftForwardedHeadersOptions` `PubSoftRateLimitPolicy` `PubSoftRateLimitPolicyMiddleware` `PubSoftRateLimitPolicyOptions` `PubSoftRateLimitRejection` `PubSoftRateLimitingMiddleware` `PubSoftRequestSaveChanges` `PubSoftRequestSaveChangesMiddleware` `SecurityHeadersMiddleware` `SecurityHeadersOptions` `WebModuleContext` `WebModuleContextExtensions`
- `PubSoft.AspNetCore.Authentication`: `ClientAssertionOptions` `ClientCredentialEndpointFilter` `ClientCredentialMvcAuthorizationFilter` `ClientCredentialOptions` `ClientCredentialVerificationResult` `ClientSignatureRequest` `IClientAssertionVerifier` `IClientCredentialVerifier` `IClientSignatureVerifier` `JwtClientAssertionVerifier` `RemoteClientCredentialOptions` `RemoteClientCredentialVerifier` `RequireClientCredentialAttribute`
- `PubSoft.AspNetCore.Authorization`: `PermissionEndpointFilter` `PermissionMvcAuthorizationFilter`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAudit` |
| `AddPubSoftClientCredential` |
| `AddPubSoftClientCredentialAuthorization` |
| `AddPubSoftControllerActivationCheck` |
| `AddPubSoftDevelopmentOnlyControllerConvention` |
| `AddPubSoftEncryptionDiagnostics` |
| `AddPubSoftForwardedHeaders` |
| `AddPubSoftGatewayRateLimiting` |
| `AddPubSoftHmacValidation` |
| `AddPubSoftJwtClientAssertionVerifier` |
| `AddPubSoftPermissionAuthorization` |
| `AddPubSoftRateLimiting` |
| `AddPubSoftRateLimitPolicy` |
| `AddPubSoftRateLimitRejection` |
| `AddPubSoftRemoteClientCredentialVerifier` |
| `AddPubSoftRequestSaveChanges` |
| `AddPubSoftSecurity` |
| `AddPubSoftServiceDefaults` |
| `AddPubSoftTenantContext` |
| `MapPubSoftHealthEndpoint` |
| `MapPubSoftStartupDiagnostics` |
| `UsePubSoftAudit` |
| `UsePubSoftCorrelationId` |
| `UsePubSoftExceptionHandling` |
| `UsePubSoftForwardedHeaders` |
| `UsePubSoftGatewayRateLimiting` |
| `UsePubSoftHmacValidation` |
| `UsePubSoftMemberScope` |
| `UsePubSoftModulesAsync` |
| `UsePubSoftRateLimiting` |
| `UsePubSoftRateLimitPolicies` |
| `UsePubSoftRequestSaveChanges` |
| `UsePubSoftSecurityHeaders` |
| `UsePubSoftServiceDefaults` |

**(options & records)**

`AllowAuthenticatedUser`, `AllowInsecureEndpoint`, `AppIdHeader`, `AppliesTo`, `ArgumentExceptionStatusCode`, `Audience`, `CacheMinutes`, `CallerTypeClaimType`, `CallerTypeMachine`, `CaptureActor`, `CaptureClientIp`, `CaptureRequestBody`, `CaptureResponseBody`, `CaptureUserAgent`, `ClaimNames`, `Claims`, `ClientAssertionHeader`, `ClientId`, `ClientIdClaimType`, `ClientIdHeader`, `ClientIdWindowSeconds`, `ClientSecretHeader`, `ClockSkew`, `Configuration`, `ConfigureRequest`, `ContentSecurityPolicy`, `ControllerContext`, `CorrelationHeaderName`, `CountFailuresOnly`, `DefaultMessage`, `DefaultStatusCode`, `DomainExceptionStatusCode`, `EchoResponseHeader`, `Enabled`, `EnableHstsInDevelopment`, `Endpoint`, `Environment`, `ExcludedPathPrefixes`, `FailurePermitLimit`, `FailureRateLimitEnabled`, `FailureWindowSeconds`, `ForwardedFor`, `ForwardedProto`, `ForwardLimit`, `HeaderName`, `HealthPathPrefixes`, `HealthPermitLimit`, `HealthWindowSeconds`, `HelpLink`, `HResult`, `IdentifierSelector`, `InboundHeaderNames`, `InnerHandler`, `InvalidOperationExceptionStatusCode`, `IsFailureResponse`, `KeyNotFoundStatusCode`, `Logger`, `LoginPathPrefixes`, `LoginPermitLimit`, `LoginWindowSeconds`, `MaxAssertionLifetime`, `MaxCapturedBodyLength`, `MaxClientIdsPerIp`, `MaxIdentifiers`, `MaximumBodyBytes`, `MaxTrackedIps`, `MetadataProvider`, `Method`, `ModelBinderFactory`, `NegativeCacheSeconds`, `Nonce`, `NonceHeader`, `NotFoundPermitLimit`, `NotFoundRateLimitEnabled`, `NotFoundWindowSeconds`, `OAuthFailureLimit`, `OAuthPathPrefixes`, `OAuthPerIpPermitLimit`, `OAuthPermitLimit`, `OAuthWindowSeconds`, `ObjectValidator`, `PerEndpoint`, `PermissionsPolicy`, `PermitLimit`, `ProbeCiphertext`, `ProblemDetailsFactory`, `QueryString`, `QueueLimit`, `ReadBody`, `ReadHeader`, `RealIp`, `ReferrerPolicy`, `RequestsPerWindow`, `RequireBodyHash`, `ResponseHeaderName`, `ServiceProvider`, `Services`, `ShutdownToken`, `Signature`, `SignatureHeader`, `Source`, `StrictTransportSecurity`, `Success`, `TenantId`, `Timeout`, `Timestamp`, `TimestampHeader`, `TrustAnyProxy`, `TrustedNetworks`, `TrustedProxies`, `UnauthorizedAccessStatusCode`, `UnauthorizedMessage`, `ValidateAnonymousPermitLimit`, `ValidateFailureLimit`, `ValidatePathPrefixes`, `ValidatePerIpPermitLimit`, `ValidatePermitLimit`, `ValidateWindowSeconds`, `WindowSeconds`, `WindowSize`, `XContentTypeOptions`, `XFrameOptions`

<!-- pubsoft:api-surface:end -->

## Verification

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~ExceptionHandlingMiddlewareTests
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~RateLimitingMiddlewareTests
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~RequestSaveChangesMiddlewareTests
```

