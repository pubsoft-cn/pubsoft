---
purpose: package-level hosting guide for PubSoft.Edge
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-18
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
| `edge.scheme-not-accepted` / `edge.unknown-scheme` / `edge.client-not-configured` | scheme/client configuration mismatch | fix client configuration |
| `edge.rate-limited` / `edge.failure-rate-limited` | total / failure limit hit | back off per `Retry-After`; failure-limit additionally means stop hammering broken calls |
| `edge.sign-service-not-configured` / `edge.nonce-store-not-configured` / `edge.session-service-not-configured` | host wiring missing | server-side bug — escalate to the host operator |
| `edge.auth-error` | exception during authentication | retry later; escalate if persistent |

Business handlers throw `EdgeException(code, message, subCode, subMessage)` — pick a coarse `code` from `EdgeErrorCodes` and define **your own stable sub-code vocabulary in a business namespace** (e.g. `inventory.insufficient-stock`); the `edge.*` namespace is reserved for the gateway. Treat business sub-codes as published API contract: stable, enumerated, documented.

## Credential schemes

| Scheme | Credential | Use |
|---|---|---|
| `hmac` | HMAC-SHA256 signature | Third-party apps, devices (default) |
| `session` | sessionKey | Mini-program/H5 after login |
| `md5` | MD5 signature | Legacy clients unable to use HMAC |

`md5` is compatibility-only and fail-closed by default: the gateway accepts it only when `IEdgeSchemePolicy` explicitly pins that client to `EdgeAuthScheme.Md5`. An absent or unconstrained policy does not enable it.

**Replay protection (required):** signed requests (`hmac`/`md5`) must carry a unique `nonce`; the gateway atomically consumes each nonce through `INonceStore` and rejects replays inside the signature window. Register a store in the host - `PubSoft.Security.MemoryNonceStore` for single-node deployments or a distributed implementation (e.g. Redis-backed) for multi-node gateways. Without a registered store, signature verification fails closed.
| `none` | — | Login/public endpoints |

## Sessions

`EdgeSessionManager` issues `{clientId}:{appId}:{guid}` keys; `IEdgeSessionStore` is the pluggable store (in-memory default — use a distributed store for multi-instance). Register a `TimeProvider` in DI to share one clock with session expiry validation and tests; otherwise both use `TimeProvider.System`.

For backward compatibility, `AddEdgeInMemorySession`/`AddEdgeSession<TStore>` use sliding renewal: every successful validation extends the expiry by the configured window. If the session is backed by a fixed-lifetime backend token, prefer the fixed-window registrations instead:

```csharp
builder.Services.AddEdgeInMemoryFixedWindowSession(TimeSpan.FromHours(2));
// or a distributed store:
builder.Services.AddEdgeFixedWindowSession<MyDistributedEdgeSessionStore>(TimeSpan.FromHours(2));
```

Fixed-window validation never extends the original absolute expiry. The host must keep the backend token lifetime at least as long as the whole session window (or shorten the session window); otherwise a still-valid sessionKey can expose an already-expired backend credential. Manual `EdgeSessionManager` construction can express the same posture with `SlidingRenewalEnabled = false`. Multi-instance gateways must back either mode with a distributed `IEdgeSessionStore`; the in-memory store is process-local and does not survive restart. A sessionKey remains a bearer credential for its whole window: unlike refresh-token rotation there is no reuse detection, so keep it inside TLS, revoke it on logout or suspicion, and add host-side anomaly monitoring (parallel use, impossible network movement, unexpected client/app combinations) where the threat model requires it.

## Remote sign keys

`AddRemoteEdgeSignKeys` registers a singleton `RemoteEdgeSignKeyProvider` implementing both `IEdgeSignKeyProvider` and `IEdgeSchemePolicy` — for hosts that hold edge sign keys in a remote credential registry instead of static configuration:

```csharp
builder.Services.AddRemoteEdgeSignKeys(o =>
{
    o.FetchKeys = ct => registry.GetMyEdgeCredentialsAsync(ct); // host-injected; return null on outage
    o.LocalKeys = builder.Configuration.GetSection("Edge:SignKeys")
        .Get<Dictionary<string, string>>();                      // optional fallback
});
```

- `FetchKeys` (required) — pulls this service's `EdgeSignKeyEntry` bundle (`ClientId`/`SecretKey`/optional `Scheme` pin). The registry call typically authenticates the caller itself (self-scoped); supply that credential inside the delegate — PubSoft does not bind to a registry SDK.
- Refresh: once at startup, then every `RefreshInterval` (default 5 min). A failed or null fetch keeps the last good pool. Registry entries win over `LocalKeys` on conflict.
- Until the first successful fetch, a key miss triggers a synchronous pull (bounded by `RefreshOnMissTimeout`, default 10 s; disable via `RefreshOnMiss=false`) — prevents cold-start rejections. `RefreshOnMissTimeout` bounds **every registry fetch itself** (including background refreshes and the wait for an in-flight refresh): on timeout the lookup fails closed, the overrunning delegate is cooperatively cancelled and abandoned (its late result discarded in favor of the next scheduled refresh), so a wedged registry client can neither block lookups indefinitely nor wedge key rotation. Hosts with a legitimately slow registry should raise the value.
- `Scheme` pins map to `IEdgeSchemePolicy` (`hmac`/`md5`/`session`/`none`; unknown values leave non-MD5 schemes unconstrained). Unknown clientIds return null and the gateway fails closed. `md5` is accepted only for an explicit `md5` pin, never merely because the policy is absent or unconstrained.
- Degradation is observable: the provider also implements `IEdgeSignKeyPoolStatus` (`Source` = `LocalFallback`/`Remote`/`Degraded`, `LastFetchSucceededUtc`, `LastFetchError`). `Degraded` is reported after **any** failed/timed-out fetch — including an initial registry outage where no remote bundle was ever loaded (`LocalFallback` is only the startup state before the first fetch outcome) — while a persistent outage keeps serving the last good pool or the local fallback keys by design. Wire the status into readiness checks to make the degraded state visible instead of relying on a warning log.
- Note: entries hold plaintext symmetric keys — this is key *escrow* for third-party signing protocols, not service-to-service authentication. Key rotation propagates within one `RefreshInterval`.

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
- `Edge:Gateway:MaxEnvelopeBytes` — request envelope size cap (default 1 MiB); oversized envelopes are rejected with 10413 before parsing, bounding pre-authentication JSON parse memory/CPU — size it for the largest legitimate params payload
- `Edge:RateLimit:*` — per-clientId/scheme/IP limits + failure limiting; `QueueLimit` holds a bounded number of excess requests in FIFO order for future windows instead of rejecting them immediately. Envelope clientId/method are **unauthenticated input**: `PerIpPermitLimit`/`PerIpFailurePermitLimit` (default 2000/100) are unconditional per-IP aggregate ceilings bounding the product of any clientId/method rotation; `MaxClientIdsPerIp` (default 32) bounds the distinct clientIds one IP may claim before falling back to shared IP+scheme buckets; `MaxPartitions` (default 50000) caps the counter dictionaries — at capacity unseen partitions share a single overflow bucket, so memory stays bounded even under distributed rotation. Per-IP accounting depends on `UseForwardedHeaders` restoring the real client IP ahead of the middleware when deployed behind a trusted proxy; tune the ceilings for shared-egress/NAT topologies
- `Edge:OpenApi:*` — document/UI paths (default `/edge/openapi.json` + `/edge/docs`), title, clientId example

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**(options & records)**

`ClientId`, `ClientIdExample`, `ClientIdWindowSeconds`, `ClientPermitLimit`, `Description`, `DevelopmentOnly`, `DocumentPath`, `Enabled`, `EnablePseudoPaths`, `ExpiresAt`, `FailurePermitLimit`, `FailureRateLimitEnabled`, `FailureWindowSeconds`, `FetchKeys`, `HelpLink`, `HmacPermitLimit`, `HResult`, `HttpContext`, `IsVerified`, `LastFetchSucceededUtc`, `LocalKeys`, `MaxClientIdsPerIp`, `MaxEnvelopeBytes`, `MaxPartitions`, `MaxTrackedIps`, `Md5PermitLimit`, `MemberId`, `NoneFailurePermitLimit`, `NonePermitLimit`, `OpenId`, `PerIpFailurePermitLimit`, `PerIpPermitLimit`, `QueueLimit`, `RefreshInterval`, `RefreshOnMiss`, `RefreshOnMissTimeout`, `RequestId`, `Roles`, `Scheme`, `SecretKey`, `Session`, `SessionKey`, `SessionPermitLimit`, `SlidingRenewalEnabled`, `Source`, `SwaggerUiBundleUrl`, `SwaggerUiCssUrl`, `TenantId`, `TimestampToleranceSeconds`, `Title`, `Token`, `UiEnabled`, `UiPath`, `UserId`, `Version`, `WindowSeconds`

<!-- pubsoft:api-surface:end -->
