---
purpose: package-level hosting guide for PubSoft.Resilience
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Resilience

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/core/PubSoft.Resilience/README.zh-CN.md)

Provider-neutral resilience primitives with no framework dependency — the policy layer that `PubSoft.Resilience.Http` and `PubSoft.Scheduling.Http` build on.

## Core Concepts

**`RetryPolicy`** — bounded retry with per-attempt and overall timeout budgets:

```csharp
var policy = new RetryPolicy
{
    MaxRetries = 2,                          // retries AFTER the initial attempt
    InitialDelay = TimeSpan.FromMilliseconds(200),
    JitterRatio = 0.2,
    RetryOn5xx = true,
    RetryOnConnectionFailure = true,
    RetryOnTimeout = true
};
```

- `GetDelay` returns the deterministic exponential base delay, capped at 30 s. Retry executors that use `GetDelayWithJitter` sample symmetrically inside the configured `JitterRatio` band (default ±20%) and keep the same 30 s cap; all delays consume the overall timeout
- `MaxRetries` counts retries, not total attempts (`MaxRetries = 2` → up to 3 executions)
- HTTP 408/429 response retries are explicit opt-in (`RetryOnRequestTimeout` / `RetryOnTooManyRequests`); other 4xx responses are never retried
- Caller cancellation propagates and is never treated as a retryable failure

**`CircuitBreaker`** — single-process failure-threshold circuit with half-open probing:

```csharp
var breaker = new CircuitBreaker
{
    Options = new CircuitBreakerOptions
    {
        FailureThreshold = 5,
        OpenTimeout = TimeSpan.FromSeconds(30)
    }
};
```

- Success closes/resets; failures, exhausted retries, and total-timeout failures count toward the threshold
- The default mode trips after a consecutive failure streak. `CircuitBreakerMode.RollingFailureRatio` is an explicit opt-in for noisy traffic: it trips only when at least `MinimumThroughput` outcomes inside `SamplingDuration` reach `FailureRatio`, reducing false positives from a small burst of 429/5xx responses mixed into otherwise healthy traffic
- An open breaker rejects immediately — no request is attempted
- A half-open probe is released on caller cancellation so a canceled request cannot strand the breaker
- Concurrent asynchronous calls should use `TryAcquireLease` and the lease-based outcome methods; host-only methods remain for compatibility and cannot associate a late completion with its original acquisition
- The breaker tracks a bounded host set. New hosts are rejected when capacity is full (`State.Unavailable`); tracked state is not automatically evicted
- State is in-process, keyed per breaker instance — not a distributed coordination mechanism

**`LoadBalancer`** — in-process host selection with bounded in-flight accounting:

- `PowerOfTwoChoices` reads the in-flight counts recorded through paired `IncrementRequest`/`DecrementRequest` calls
- The distinct-host set has a fixed capacity. Increments for already tracked hosts still succeed at capacity; a new distinct host throws `InvalidOperationException` rather than growing memory with caller-controlled cardinality
- `Random` and `RoundRobin` selection do not require tracking, but explicit increment/decrement calls still use the same bounded table

## Semantics and Boundaries

- Failure classification is the caller's job — the library does not guess which exceptions are transient
- No automatic application-level idempotency analysis: retry safety rules live at the adapter layer (`Resilience.Http` rejects unsafe methods entirely)
- All async APIs propagate `CancellationToken`

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `PubSoft.Resilience`: `CircuitBreaker` `CircuitBreakerLease` `CircuitBreakerMode` `CircuitBreakerOptions` `DeadlineScope` `LoadBalanceStrategy` `LoadBalancer` `RetryPolicy`
- `PubSoft.Resilience.CircuitBreaker`: `State`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**(options & records)**

`FailureRatio`, `FailureThreshold`, `InitialDelay`, `JitterRatio`, `MaxRetries`, `MinimumThroughput`, `OpenTimeout`, `Options`, `RetryOn5xx`, `RetryOnConnectionFailure`, `RetryOnRequestTimeout`, `RetryOnTimeout`, `RetryOnTooManyRequests`, `SamplingDuration`

<!-- pubsoft:api-surface:end -->

