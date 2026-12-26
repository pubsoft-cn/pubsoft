---
purpose: package-level hosting guide for PubSoft.Resilience.Http
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Resilience.Http

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Resilience.Http/README.zh-CN.md)

`PubSoft.Resilience.Http` adds bounded timeout, retry, and optional circuit-breaker behavior to a named `HttpClient`. The handler does not retry unsafe methods or requests with content, and there is no unsafe-retry override.

## Registration

```csharp
using PubSoft.Resilience;

services.AddHttpClient("catalog", client =>
    client.BaseAddress = new Uri("https://catalog.internal/"))
    .AddPubSoftHttpResilience(options =>
    {
        options.Timeout = TimeSpan.FromSeconds(8);
        options.PerAttemptTimeout = TimeSpan.FromSeconds(3);
        options.Retry = new RetryPolicy
        {
            MaxRetries = 2,
            InitialDelay = TimeSpan.FromMilliseconds(200),
            RetryOn5xx = true,
            RetryOnConnectionFailure = true,
            RetryOnTimeout = true
        };
        options.CircuitBreaker = new CircuitBreakerOptions
        {
            FailureThreshold = 5,
            OpenTimeout = TimeSpan.FromSeconds(30)
        };
    });
```

An `IConfiguration` overload binds the same options from a section — explicit per-key binding without the reflection-based binder (AOT-safe). Durations use flattened millisecond keys:

| Key | Maps to |
|---|---|
| `TimeoutMs` | `Timeout` |
| `PerAttemptTimeoutMs` | `PerAttemptTimeout` |
| `Retry:MaxRetries` / `Retry:InitialDelayMs` / `Retry:JitterRatio` / `Retry:RetryOnTimeout` / `Retry:RetryOn5xx` / `Retry:RetryOnRequestTimeout` / `Retry:RetryOnTooManyRequests` / `Retry:RetryOnConnectionFailure` | the `Retry` member |
| `CircuitBreaker:Mode` / `CircuitBreaker:FailureThreshold` / `CircuitBreaker:FailureRatio` / `CircuitBreaker:MinimumThroughput` / `CircuitBreaker:SamplingDurationMs` / `CircuitBreaker:OpenTimeoutMs` | the `CircuitBreaker` member |

```csharp
services.AddHttpClient("catalog", client =>
    client.BaseAddress = new Uri("https://catalog.internal/"))
    .AddPubSoftHttpResilience(configuration.GetSection("Resilience"));
```

The default total timeout is eight seconds; the default per-attempt timeout is five seconds. Per-attempt timeout must not exceed total timeout. The handler disables `HttpClient.Timeout` and owns these timeout budgets. Caller cancellation is propagated and is not treated as a retryable timeout. Cancellation attribution reads token state only, never the clock: once the timeout token has triggered the outcome is attributed as a timeout (counted as a circuit failure) no matter whether caller cancellation has also triggered - when a caller's own timeout closely matches the configured budgets, caller-first attribution would randomly reclassify genuine host timeouts as caller abandonment and the breaker would never see the outage. Only a caller token triggered while no timeout token has triggered is attributed as caller cancellation.

## Retry Safety

Retries are limited to requests with no content and one of these methods: GET, HEAD, OPTIONS, or TRACE. The retry policy can select 5xx responses, connection failures, and timeouts; HTTP 408/429 retries require explicit `RetryOnRequestTimeout` / `RetryOnTooManyRequests` opt-in, and other 4xx responses are not retried. `MaxRetries` counts retries after the initial attempt. Backoff doubles from `InitialDelay`, is capped at 30 seconds, and the handler applies bounded symmetric jitter (`JitterRatio`, default ±20%). A valid `Retry-After` header on a retryable response is treated as a minimum delay: the effective wait is the larger of backoff-with-jitter and `Retry-After`. If that minimum cannot fit even the total timeout budget, the handler returns the response instead of retrying. All delays still consume the total timeout budget. Intermediate retry responses are disposed.

The method/body safety check cannot establish application-level idempotency. Only enable retries for endpoints whose semantics are safe to repeat. POST/PUT/DELETE and any request carrying content are never retried by this handler, even if a retry policy is configured. Use a separate, explicitly reviewed design if a non-safe operation needs replay; do not assume this handler can be overridden through options.

## Circuit Breaker

When configured, the breaker is keyed by request host. Successful responses close/reset the host's failure state; failed responses, exhausted transport/timeouts, and total-timeout failures count toward the threshold. HTTP 5xx, 408, and 429 count as failures; 2xx responses count as success. Other statuses (3xx and client-error 4xx) count neither way: they prove HTTP reachability but not recovery, so they neither open the breaker nor reset an ongoing failure streak — interspersed 404s during an outage can no longer mask it, and a half-open probe answered with a client error releases the probe slot without closing the circuit. The default consecutive-count mode is intentionally simple. High-traffic clients that can produce noisy 429 bursts (for example a broken caller loop) should explicitly opt into `CircuitBreakerMode.RollingFailureRatio` and tune `FailureRatio`, `MinimumThroughput`, and `SamplingDuration`; this reduces host-wide false positives without hiding a sustained failure majority. An open breaker rejects the request with `HttpRequestException`. The breaker tracks a bounded host set; new hosts are rejected when capacity is full. Per-request leases ensure late responses or cancellations cannot complete or release a newer half-open probe. Caller cancellation releases its own half-open probe so it cannot strand the breaker. Breaker state is in process and tied to the handler's `CircuitBreaker` instance; it is not a distributed coordination mechanism.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `HttpResilienceServiceCollectionExtensions` `SecureRedirectHttpClientBuilderExtensions`
- `PubSoft.Resilience.Http`: `BoundedHttpContentExtensions` `HttpResilienceOptions` `HttpResilienceRequestExtensions` `PubSoftHttpResilienceHandler`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftHttpResilience` |

**(options & records)**

`CircuitBreaker`, `InnerHandler`, `PerAttemptTimeout`, `Retry`, `Timeout`

<!-- pubsoft:api-surface:end -->

## Verification

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~HttpResilienceHandlerTests
bash scripts/verify-package-consumer.sh
```

