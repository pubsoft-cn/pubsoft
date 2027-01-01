---
purpose: package-level hosting guide for PubSoft.Edge
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Edge

Server-side Edge RPC gateway — a single POST endpoint dispatching `method` to handlers with pluggable credential schemes, session management, and rate limiting.

Serves as the uniform client entry point for mini-programs, H5 pages, third-party apps, and devices.

## Setup

```csharp
builder.Services.AddEdgeGateway();
builder.Services.AddEdgeInMemorySession(TimeSpan.FromHours(2));
builder.Services.AddSingleton<IEdgeSignKeyProvider, MySignKeyProvider>();
builder.Services.AddEdgeRateLimiting(builder.Configuration);
builder.Services.AddEdgeHandler<PingHandler>();

var app = builder.Build();
app.UseEdgeRateLimiting("/rpc");
app.UseEdgeGateway("/rpc");
```

## Handlers

```csharp
public class PingHandler : EdgeHandlerBase<PingParams>
{
    public override string Method => "demo.ping";

    protected override Task<EdgeRpcResponse> ExecuteAsync(PingParams p, EdgeContext ctx, CancellationToken ct)
        => Task.FromResult(Success(new { ok = true }));
}
```

- `IEdgeHandler.Schemes` declares accepted schemes (default Hmac + Session); `[EdgeScheme(...)]` overrides
- `EdgeContext` exposes `ClientId`, `RequestId`, `Session` (+ `UserId`/`MemberId`/`Roles`/`Token`)
- Throw `EdgeException(code, message)` for business errors

## Error model

Errors are layered open-platform style (alipay/淘宝 open-gateway convention): the gateway always returns HTTP 200 and the wire carries `code` + `subCode` + human-readable `message`/`subMessage`.

- **`code` is the coarse category** (`EdgeErrorCodes`, mirroring HTTP status semantics: `10400` malformed, `10401` auth failed, `10403` forbidden, `10404` not found, `10409` conflict, `10413` too large, `10429` rate limited, `10500/10503/10504` server-side). Use it only for coarse retry/escalation decisions — many distinct error situations share one value by design.
- **`subCode` is the machine-readable detail clients branch on.** Gateway errors carry the stable `EdgeSubCodes` vocabulary below; never parse `message` for branching. Client-side, `EdgeRpcException.SubCode`/`SubMessage` capture both fields.

| subCode | meaning | typical client reaction |
|---|---|---|
| `edge.malformed-envelope` | request JSON failed to parse | fix serialization; no retry |
| `edge.missing-method` / `edge.missing-client-id` / `edge.missing-nonce` / `edge.missing-session-key` | required envelope field absent | fix the client; no retry |
| `edge.invalid-params` / `edge.invalid-argument` | params failed deserialization / validation | fix the call; no retry |
| `edge.invalid-timestamp` | timestamp outside tolerance | sync client clock, then retry |
| `edge.payload-too-large` | envelope over the configured cap | shrink payload or raise host cap |
| `edge.method-not-found` | method not registered | check method name/catalog |
| `edge.invalid-signature` | signature verification failed | check key pair/canonicalization; no blind retry |
| `edge.nonce-reused` | nonce already consumed — replay | security signal; investigate, never retry the same nonce |
| `edge.session-invalid` | sessionKey expired or unknown | re-login, then retry once |
| `edge.session-client-mismatch` | sessionKey was issued to a different clientId | do not reuse sessions across clients; re-login under the correct client |
| `edge.scheme-not-accepted` / `edge.unknown-scheme` / `edge.client-not-configured` | scheme/client configuration mismatch | fix client configuration |
| `edge.rate-limited` / `edge.failure-rate-limited` | total / failure limit hit | back off per `Retry-After`; failure-limit additionally means stop hammering broken calls |
| `edge.sign-service-not-configured` / `edge.nonce-store-not-configured` / `edge.session-service-not-configured` | host wiring missing | server-side bug — escalate to the host operator |
| `edge.auth-error` | exception during authentication | retry later; escalate if persistent |

Business handlers throw `EdgeException(code, message, subCode, subMessage)` — pick a coarse `code` from `EdgeErrorCodes` and define **your own stable sub-code vocabulary in a business namespace** (e.g. `inventory.insufficient-stock`); the `edge.*` namespace is reserved for the gateway. Treat business sub-codes as published API contract: stable, enumerated, documented.

## Credential schemes

| Scheme | Credential | Use |
|---|---|---|
| `hmac` | HMAC-SHA256 signature | Trusted third-party apps, controlled devices, service-to-service edge callers |
| `session` | sessionKey | Mini-program/H5/public clients after login |
| `none` | — | Login/bootstrap/public endpoints only |
| `md5` | MD5 signature | Legacy clients unable to use HMAC; time-boxed migration only |

Admission is decided on two independent axes:

1. **Handler declaration** — `IEdgeHandler.Schemes` (or `[EdgeScheme(...)]`) states which credential shapes are semantically acceptable for that method.
2. **Client registration policy** — `IEdgeClientPolicyProvider` returns an `EdgeClientPolicy` whose `AllowedSchemes` states which credential shapes that registered client may use.

The effective surface is the intersection. A client policy cannot widen a handler declaration, and a handler declaration cannot widen a client registration. `md5` is doubly explicit: it must be present on both sides.

`EdgeClientPolicy` separates registration from signing material:

```csharp
new EdgeClientPolicy("public-client", [EdgeAuthScheme.None, EdgeAuthScheme.Session]);
new EdgeClientPolicy("trusted-client", [EdgeAuthScheme.Hmac], "server-held-secret");
```

A public client can therefore allow `none`/`session` without pretending that a distributed HMAC secret is a security boundary. The constructor is fail-closed: an empty scheme set, an undefined scheme, HMAC/MD5 without secret material, or secret material on a non-signing policy is invalid. `Enabled=false` rejects every scheme. Diagnostic rendering redacts `SecretKey`.

`none` is not client authentication. A public clientId is useful for governance, quota classification, audit, and capability narrowing, but it is not proof of caller identity; business identity must come from the session or another verified credential.

Unknown clientIds are an explicit migration decision:

- `EdgeUnknownClientBehavior.LegacyOpen` (alpha migration default) preserves unpinned legacy behavior for non-MD5 schemes and logs a warning so client inventory is visible.
- `EdgeUnknownClientBehavior.Reject` is the target production posture.
- MD5 requires explicit registration in both modes.

**Replay protection (required):** signed requests (`hmac`/`md5`) must carry a unique `nonce`; the gateway atomically consumes each nonce through `INonceStore` and rejects replays inside the signature window. Register a store in the host - `PubSoft.Security.MemoryNonceStore` for single-node deployments or a distributed implementation (e.g. Redis-backed) for multi-node gateways. Without a registered store, signature verification fails closed.

## Sessions

`EdgeSessionManager` issues `{clientId}:{appId}:{guid}` keys; `IEdgeSessionStore` is the pluggable store (in-memory default — use a distributed store for multi-instance). Register a `TimeProvider` in DI to share one clock with session expiry validation and tests; otherwise both use `TimeProvider.System`.

Sessions now persist the issuing `ClientId` and login `AppId` as typed fields. The gateway rejects a sessionKey presented under a different envelope clientId with `edge.session-client-mismatch`; handlers read the server-authoritative login application through `EdgeContext.AppId` (or `EdgeContext.Session.AppId`) instead of trusting an appId supplied in business parameters or reverse-parsing the sessionKey string.

For backward compatibility, `AddEdgeInMemorySession`/`AddEdgeSession<TStore>` use sliding renewal: every successful validation extends the expiry by the configured window. If the session is backed by a fixed-lifetime backend token, prefer the fixed-window registrations instead:

```csharp
builder.Services.AddEdgeInMemoryFixedWindowSession(TimeSpan.FromHours(2));
// or a distributed store:
builder.Services.AddEdgeFixedWindowSession<MyDistributedEdgeSessionStore>(TimeSpan.FromHours(2));
```

Fixed-window validation never extends the original absolute expiry. The host must keep the backend token lifetime at least as long as the whole session window (or shorten the session window); otherwise a still-valid sessionKey can expose an already-expired backend credential. Manual `EdgeSessionManager` construction can express the same posture with `SlidingRenewalEnabled = false`. Multi-instance gateways must back either mode with a distributed `IEdgeSessionStore`; the in-memory store is process-local and does not survive restart. A sessionKey remains a bearer credential for its whole window: unlike refresh-token rotation there is no reuse detection, so keep it inside TLS, revoke it on logout or suspicion, and add host-side anomaly monitoring (parallel use, impossible network movement, unexpected client/app combinations) where the threat model requires it.

## Remote client policies and sign keys

`AddRemoteEdgeSignKeys` registers a singleton `RemoteEdgeSignKeyProvider` implementing `IEdgeSignKeyProvider`, the legacy `IEdgeSchemePolicy`, the target-shape `IEdgeClientPolicyProvider`, and `IEdgeSignKeyPoolStatus`. It is for hosts that hold edge credentials in a remote registry instead of static configuration.

Target-shape registration uses client policies:

```csharp
builder.Services.AddRemoteEdgeSignKeys(o =>
{
    o.FetchClientPolicies = ct => registry.GetMyEdgeClientPoliciesAsync(ct); // host-injected; null on outage
    o.LocalKeys = builder.Configuration.GetSection("Edge:TrustedFallbackKeys")
        .Get<Dictionary<string, string>>();                                   // optional trusted Hmac fallback
});
```

Configure exactly one fetch shape:

- `FetchClientPolicies` (target) — returns `EdgeClientPolicy` entries with independent `AllowedSchemes`, `SecretKey`, and `Enabled` axes. In this mode a local fallback key is treated as an explicitly trusted emergency client limited to `hmac`.
- `FetchKeys` (legacy migration) — returns `EdgeSignKeyEntry` (`ClientId`/`SecretKey`/optional single `Scheme` pin). A missing/empty legacy pin keeps the historical unpinned non-MD5 shape `[hmac, session, none]`; an explicit pin becomes a singleton set. An unrecognized non-empty pin invalidates the bundle rather than silently widening admission. Secret material is dropped from the modern projection for `none`/`session`-only pins because those schemes do not use it.

The registry call typically authenticates the caller itself (self-scoped); supply that credential inside the delegate — PubSoft does not bind to a registry SDK. Refresh happens once at startup and then every `RefreshInterval` (default 5 min). A failed, null, or invalid bundle keeps the last good pool; registry entries win over `LocalKeys` on conflict.

Until the first successful fetch, a key miss triggers a synchronous pull (bounded by `RefreshOnMissTimeout`, default 10 s; disable via `RefreshOnMiss=false`) — prevents cold-start rejections. `RefreshOnMissTimeout` bounds **every registry fetch itself** (including background refreshes and the wait for an in-flight refresh): on timeout the lookup fails closed, the overrunning delegate is cooperatively cancelled and abandoned (its late result discarded in favor of the next scheduled refresh), so a wedged registry client can neither block lookups indefinitely nor wedge key rotation. Hosts with a legitimately slow registry should raise the value.

Degradation is observable through `IEdgeSignKeyPoolStatus` (`Source` = `LocalFallback`/`Remote`/`Degraded`, `LastFetchSucceededUtc`, `LastFetchError`). `Degraded` is reported after **any** failed/timed-out fetch — including an initial registry outage where no remote bundle was ever loaded (`LocalFallback` is only the startup state before the first fetch outcome) — while a persistent outage keeps serving the last good pool or local fallback keys by design. Wire the status into readiness checks to make the degraded state visible instead of relying on a warning log.

Note: signature entries hold plaintext symmetric keys — this is key *escrow* for third-party signing protocols, not service-to-service authentication. Key rotation propagates within one `RefreshInterval`.

## OpenAPI (opt-in)

A single method-dispatch endpoint is invisible to Swashbuckle, so the gateway can emit its own document — generated from the registered `IEdgeHandler` set plus XML doc comments on handlers/params:

```csharp
builder.Services.AddEdgeGateway(o => o.EnablePseudoPaths = true);
builder.Services.AddEdgeOpenApi(builder.Configuration); // Edge:OpenApi
app.MapEdgeOpenApi("/rpc");
```

- `GET /edge/openapi.json` — OpenAPI 3.0.3: real envelope endpoint + one pseudo-path per method + `x-edge-methods` catalog
- `GET /edge/docs` — Swagger UI (CDN assets, disable via `Edge:OpenApi:UiEnabled=false`)
- `EnablePseudoPaths` (default off) — accepts `POST /rpc/{method}` where the path tail overrides `envelope.method`; rate limiting covers pseudo-paths, and the document only lists them when enabled. For `hmac`/`md5` requests the signature must be computed over the *path* method (the gateway overrides `envelope.method` before verifying).
- The document exposes the full method catalog — mapped **only in Development** by default (`DevelopmentOnly`); set it false for non-dev exposure and gate by network/auth yourself
- Edge credentials live inside the JSON envelope body, which standard OpenAPI `securitySchemes` cannot represent (apiKey locations are only query/header/cookie). The document therefore uses the `x-edge-auth` extension plus per-method `schemes` in `x-edge-methods` instead of pretending this is a standard apiKey location.
- Parameter `required` means the key is required on the wire. Plain non-nullable CLR properties are not automatically required because `System.Text.Json` accepts their absence and applies constructor/default values; explicit serializer-required metadata is required. Nullable value/reference annotations are emitted as OpenAPI `nullable` metadata.
- `/edge/docs` loads Swagger UI from a CDN (`SwaggerUiCssUrl`/`SwaggerUiBundleUrl`) — self-host the assets or set `UiEnabled=false` for air-gapped or hardened deployments
- The `/edge/*` defaults are deliberately namespaced so they can coexist with `PubSoft.AspNetCore.Docs` (`/docs` + `/docs/catalog`) and with a host's own OpenAPI surface.
- `subMessage` carries raw upstream/transport detail (e.g. `HttpRequestException.Message`, which may include internal hostnames) — treat it as integrator-facing diagnostics, not C-end copy; suppress it at the handler/host layer if the response reaches end users

## Configuration

- `Edge:Gateway:TimestampToleranceSeconds` — signature timestamp window (default 300, 0 disables)
- `Edge:Gateway:EnablePseudoPaths` — accept `POST /rpc/{method}` pseudo-paths (default false)
- `Edge:Gateway:UnknownClientBehavior` — `LegacyOpen` migration mode (default) or target `Reject` for unregistered clientIds
- `Edge:Gateway:MaxEnvelopeBytes` — request envelope size cap (default 1 MiB); oversized envelopes are rejected with 10413 before parsing, bounding pre-authentication JSON parse memory/CPU — size it for the largest legitimate params payload
- `Edge:RateLimit:*` — per-clientId/scheme/IP limits + failure limiting; `QueueLimit` holds a bounded number of excess requests in FIFO order for future windows instead of rejecting them immediately. Envelope clientId/method are **unauthenticated input**: `PerIpPermitLimit`/`PerIpFailurePermitLimit` (default 2000/100) are unconditional per-IP aggregate ceilings bounding the product of any clientId/method rotation; `MaxClientIdsPerIp` (default 32) bounds the distinct clientIds one IP may claim before falling back to shared IP+scheme buckets; `MaxPartitions` (default 50000) caps the counter dictionaries — at capacity unseen partitions share a single overflow bucket, so memory stays bounded even under distributed rotation. Per-IP accounting depends on `UseForwardedHeaders` restoring the real client IP ahead of the middleware when deployed behind a trusted proxy; tune the ceilings for shared-egress/NAT topologies
- `Edge:OpenApi:*` — document/UI paths (default `/edge/openapi.json` + `/edge/docs`), title, clientId example

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**(options & records)**

`AppId`, `ClientId`, `ClientIdExample`, `ClientIdWindowSeconds`, `ClientPermitLimit`, `Description`, `DevelopmentOnly`, `DocumentPath`, `Enabled`, `EnablePseudoPaths`, `ExpiresAt`, `FailurePermitLimit`, `FailureRateLimitEnabled`, `FailureWindowSeconds`, `FetchClientPolicies`, `FetchKeys`, `HelpLink`, `HmacPermitLimit`, `HResult`, `HttpContext`, `IsVerified`, `LastFetchSucceededUtc`, `LocalKeys`, `MaxClientIdsPerIp`, `MaxEnvelopeBytes`, `MaxPartitions`, `MaxTrackedIps`, `Md5PermitLimit`, `MemberId`, `NoneFailurePermitLimit`, `NonePermitLimit`, `OpenId`, `PerIpFailurePermitLimit`, `PerIpPermitLimit`, `QueueLimit`, `RefreshInterval`, `RefreshOnMiss`, `RefreshOnMissTimeout`, `RequestId`, `Roles`, `Scheme`, `SecretKey`, `Session`, `SessionKey`, `SessionPermitLimit`, `SlidingRenewalEnabled`, `Source`, `SwaggerUiBundleUrl`, `SwaggerUiCssUrl`, `TenantId`, `TimestampToleranceSeconds`, `Title`, `Token`, `UiEnabled`, `UiPath`, `UnknownClientBehavior`, `UserId`, `Version`, `WindowSeconds`

<!-- pubsoft:api-surface:end -->
