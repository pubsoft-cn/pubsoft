---
purpose: package-level hosting guide for PubSoft.Scheduling.Http
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Scheduling.Http

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Scheduling.Http/README.zh-CN.md)

HTTP executors for `PubSoft.Scheduling` jobs — no ASP.NET Core dependency.

## Registration

```csharp
services.AddPubSoftHttpExecutors();
// then configure jobs: ExecutorType "Http.Probe" or "Http.Resilient"
```

## Executors

| Executor | Behavior | Use for |
|---|---|---|
| `Http.Probe` | Single request; validates URL/headers/timeout + expected status; never retries | health/liveness checks |
| `Http.Resilient` | `PubSoft.Resilience` retry/circuit policy; async token acquisition for authenticated targets | calling internal HTTP endpoints |

`Http.Resilient` retries only bodyless `GET`/`HEAD`/`OPTIONS`/`TRACE` by default. Other methods or requests with content require the host to set `AllowUnsafeRetries = true` after confirming endpoint idempotency. Tokens, URLs, and credentials are never logged; error surfaces are sanitized.

The circuit breaker is keyed by host and shared across jobs, so only host-health evidence is recorded: transport failures and timeouts count as failures, as do HTTP 5xx, 408, and 429; any 2xx counts as success even when it is not the status the job expected, because the host demonstrably processed the request. Client-error statuses (3xx/4xx) and client-side validation failures that never contacted the host (egress-guard blocks, invalid headers, unavailable tokens) count neither way — a polling job that occasionally receives 404s cannot open the circuit and block unrelated jobs to the same host, and interspersed client errors cannot reset an ongoing failure streak either. Cancellation attribution reads token state only, never the clock: once the job deadline token has triggered the outcome is attributed as a timeout (counted as host failure) no matter whether caller cancellation has also triggered; only a caller token triggered while the deadline token has not is propagated as caller cancellation.

## Egress control (SSRF)

Job URLs are constrained so a low-trust job writer cannot aim the scheduler at
internal or cloud-metadata endpoints:

- `HttpExecutorOptions.BlockPrivateNetworks` (default **true**) — refuses targets
  resolving to non-public addresses (RFC1918, loopback, link-local incl. cloud
  metadata `169.254.x.x`, CGNAT, multicast, reserved/transition ranges incl.
  well-known NAT64 `64:ff9b::/96`). The check
  runs **at connect time** via a `ConnectCallback` that resolves and pins the
  address itself, so DNS rebinding between validation and connect is closed.
- `HttpExecutorOptions.AllowedHosts` (default empty = no allowlist) — exact hosts
  (`api.example.com`) or suffix wildcards (`.example.com` / `*.example.com`).
  Configure it for strict egress isolation.
- `HttpExecutorOptions.FollowRedirects` (default **false**) — when enabled,
  redirects are followed manually (max 8): every hop is re-validated against the
  same scheme/allowlist/private-address rules, and the `TokenRef` credential
  header and configured headers are stripped when a hop changes origin. A redirect
  that would resend a non-empty request body across origins is rejected; 301/302
  `POST` and 303 method downgrades to `GET` may proceed without the body.
- `HttpExecutorOptions.UseSystemProxy` (default **false**) — env/system proxies
  would bypass the connect-time check, so direct egress is the default; options
  validation **rejects** `UseSystemProxy` + `BlockPrivateNetworks` together.

Set `BlockPrivateNetworks = false` only when jobs legitimately probe inside the
host's own network (e.g. intranet health checks).

## Boundaries

Job registration, bitmask schedules, engine limits, and state stores live in [PubSoft.Scheduling](../../platform/PubSoft.Scheduling/README.md). This package adds executors only.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `HttpExecutorServiceCollectionExtensions`
- `PubSoft.Scheduling.Http`: `HttpExecutorConfig` `HttpExecutorOptions` `ProbeExecutor` `ResilientExecutor` `TokenRef`
Redirects are followed manually with per-hop target re-validation. When a redirect changes origin (scheme, host, or port), job-configured headers and the token header are no longer forwarded — credentials never cross origins. Redirects that would resend a non-empty request body to a different origin fail closed.

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftHttpExecutors` |

**(options & records)**

`AllowUnsafeRetries`, `BlockPrivateNetworks`, `CircuitFailureThreshold`, `CircuitOpenTimeout`, `CredentialKey`, `DefaultTimeout`, `ExpectStatusCodes`, `FollowRedirects`, `HeaderName`, `HeaderPrefix`, `Headers`, `MaxResponseBytes`, `Method`, `Retry`, `Timeout`, `Token`, `UseSystemProxy`

<!-- pubsoft:api-surface:end -->

