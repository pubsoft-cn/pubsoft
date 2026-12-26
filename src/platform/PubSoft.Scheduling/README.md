---
purpose: package-level hosting guide for PubSoft.Scheduling
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Scheduling

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Scheduling/README.zh-CN.md)


`PubSoft.Scheduling` is a Generic Host background scheduler with explicit executor and result-processor contracts. The core package has no ASP.NET, EF Core, or Redis dependency. It provides opt-in distributed leases through the host lock abstraction and opt-in compressed misfire recovery; durable state still requires a persistent `IStateStore`.

## Registration

Register the scheduler, its job configuration, and singleton executor/processor implementations:

```csharp
using PubSoft.Scheduling;

services.AddPubSoftScheduler(options =>
{
    options.LoopInterval = TimeSpan.FromSeconds(1);
    options.ErrorDelay = TimeSpan.FromSeconds(5);
    options.MaxConcurrentJobs = 8;
    options.Jobs.Add(new ScheduledJob
    {
        Name = "daily-report",
        ExecutorType = "report",
        Schedule = ScheduleMasks.DailyAt(hour: 2, minute: 30),
        ResultProcessors = ["logging"]
    });
});
services.AddExecutor<ReportExecutor>();
services.AddResultProcessor<LoggingResultProcessor>();
```

`AddPubSoftScheduler` registers a hosted worker and `MemoryStateStore` unless the host has already registered another `IStateStore`. For multi-replica deployments set `SchedulerOptions.DistributedLocking = true` — every due job then acquires `pubsoft:sched:{jobName}` via the host's `IDistributedLock` (Redis impl in `PubSoft.Caching.Redis`); when locking is enabled but no lock is registered every job is skipped (fail-closed, not silently concurrent). The lock provides mutual exclusion only, not once-per-tick execution: a fast job that completes and releases on one instance can be re-acquired for the same occurrence by another instance whose tick arrives slightly later. Executors must therefore be idempotent per scheduled occurrence; occurrence-level exactly-once is intentionally out of scope. `DistributedLockLease` (default 5 min) must exceed the longest expected execution including retries plus the result-state write. PubSoft deliberately does not auto-renew the lease: renewal can hide a stuck job and extend a lost correctness boundary indefinitely. When the acquired handle implements `IFencedLockHandle`, its fencing token is exposed to executors on `JobExecutionContext.FencingToken`; protected resources must validate that token because lease expiry alone cannot retract work already in flight. The lease is held until the result state write finishes, then released best-effort. Job names must be unique case-insensitively, and every configured executor/processor name must resolve at runtime. Executors and processors are singletons; keep them thread-safe and use `IServiceScopeFactory` when scoped work such as a DbContext is required.

## Schedule Masks

`ScheduleMasks` provides interval, daily, and weekly helpers. `ScheduleMask` is a six-field calendar bitmask for seconds, minutes, hours, day-of-month, month, and day-of-week. All selected calendar fields must match. Matching uses the supplied `DateTimeOffset` fields and offset; choose the intended time zone explicitly when supplying the scheduler's `TimeProvider`/clock.

```csharp
var everyTenMinutes = ScheduleMasks.EveryMinutes(10);
var weekdaysAtNine = new ScheduleMask(
    seconds: 1UL,
    minutes: 1UL,
    hours: 1U << 9,
    daysOfMonth: 0xFFFFFFFE,
    months: 0x1FFE,
    daysOfWeek: (byte)((1 << (int)DayOfWeek.Monday)
        | (1 << (int)DayOfWeek.Tuesday)
        | (1 << (int)DayOfWeek.Wednesday)
        | (1 << (int)DayOfWeek.Thursday)
        | (1 << (int)DayOfWeek.Friday));
```

Schedules are polled against the current timestamp. By default a matching time that passes while the process is stopped is ignored after restart (`JobMisfirePolicy.Ignore`). The engine does not implement cron parsing or daylight-saving policy beyond the supplied timestamp offset.

When binding jobs from configuration (`AddPubSoftScheduler(IConfiguration)`), a job's `Schedule` accepts either one interval shortcut or the six bitmask fields — never both:

```json
"Schedule": { "EveryMinutes": 5 }
"Schedule": { "Seconds": 1, "Minutes": 1, "Hours": 16777215,
              "DaysOfMonth": 4294967294, "Months": 8190, "DaysOfWeek": 127 }
```

`EverySeconds` / `EveryMinutes` / `EveryHours` map to the `ScheduleMasks` helpers and are the recommended form — raw masks like `"Minutes": 1` select *minute 0*, not "every minute", and cannot be reviewed by eye. Unknown keys, scalar cron strings, `Cron` keys, and shortcut/bitmask mixes all fail the bind with an explicit error. At startup the hosted service logs every job's decoded schedule (`ScheduleMask.Describe()`, e.g. `seconds={0} minutes=* hours=* ...`) and warns when a job fires every second inside a restricted window.

`ExecutorConfig`/`ResultProcessorConfig` payloads re-type scalar values for typed members only on faithful round-trip: `"401"` becomes a JSON number for `ExpectStatusCodes`, while `"007"` and `"+123"` stay strings. String-typed members (header values, template parameters) accept the re-typed tokens and recover the original text, so a configured `"8000"` still arrives as the string `"8000"`. Consumers that deserialize these payloads must use the package `JsonSerializerContext`s — they carry `ScalarStringJsonConverter`; a custom `JsonSerializerOptions` without it re-introduces the number-token failure.

## Execution and State

The engine runs enabled jobs matching the current timestamp, bounded by `MaxConcurrentJobs`. Executor exceptions become a generic failed `JobResult`; configured result processors run sequentially afterward, and processor failures are logged without preventing later processors or the state update. Host cancellation propagates through the executor and processors.

Per-job execution controls:

- `PreventOverlap` (default `true`, in-process only) — a due tick is skipped while a previous run of the same job is still executing on this host. Multi-instance deployments still need an external lease; overlap skips are logged and do not overwrite the stored last result.
- `Timeout` — per-attempt timeout, cooperative: the attempt receives a cancellation that surfaces as a failed `JobResult` with status `408` when the executor honours it (host shutdown still cancels immediately; an executor ignoring the token is not force-killed).
- `Retry` — bounded exponential backoff (`MaxAttempts` / `InitialDelay` / `BackoffFactor` / `MaxDelay`). Retries apply to thrown exceptions, job timeouts, and failed results flagged `Retryable = true`. A failed result **without** `Retryable` is final: executors must opt in per failure so persistent errors are not masked behind retries.

```csharp
options.Jobs.Add(new ScheduledJob
{
    Name = "rollup", ExecutorType = "rollup",
    Schedule = ScheduleMasks.EveryMinutes(10),
    Timeout = TimeSpan.FromMinutes(5),
    Retry = new JobRetryPolicy { MaxAttempts = 3, InitialDelay = TimeSpan.FromSeconds(2) }
});
```

Retries add latency inside a single due tick; they do not replace idempotent job design, and a retried job still re-executes the whole `ExecuteAsync` body — keep attempt-level work idempotent.

`JobMisfirePolicy.FireOnce` is explicit per-job opt-in recovery. When the current tick is not an exact match, the engine finds the latest scheduled occurrence at or before the tick. If that occurrence is within `SchedulerOptions.MisfireWindow` (default five minutes, maximum seven days) and the stored last result has an older `ScheduledTime`, the engine executes that latest occurrence once with `JobExecutionContext.IsMisfireRecovery = true`; older missed occurrences are compressed into the single run and are not replayed individually. With distributed locking enabled, the watermark is rechecked inside the lease before execution. Recovery requires a previous engine-written result: a job that has never executed has no trusted watermark, and memory state cannot recover across process restart. State-write failure can therefore cause a repeated side effect on the next evaluation, so misfire jobs must remain idempotent. The engine additionally keeps a process-local misfire watermark per job name that can skip the store read on the fast path: within one process lifetime, a job name shares its watermark lifecycle. If the host rewinds persisted state or deliberately recreates a same-name job as a new lifecycle, the in-memory watermark can lead the store and suppress recovery the store would otherwise trigger - treat job-name reuse within a process as the same logical job, or restart the process when state is reset.

The default `MemoryStateStore` is process-local and volatile. It keeps last results for seven days and supports custom state with optional expiry. Its capacity is bounded; it reclaims expired entries on reads or under write pressure and rejects new keys when still full. It has no background expiry sweep, so unused expired entries can remain until pressure or instance disposal. It is suitable for development or a single-process deployment where losing state on restart is acceptable. It is also tenant-blind: one process-wide keyspace is shared under every ambient tenant, so multi-tenant hosts require the EF Core store even when persistence is not the goal. For persistence, use the separate `PubSoft.Scheduling.EntityFrameworkCore` package and validate its provider behavior for the production database. Persistence alone still does not add atomic read-modify-write or make an external side effect exactly-once; it only lets the lease/misfire watermark survive restart.

## Fenced Workers

`AddPubSoftFencedWorker` collapses the "periodic sweep takes the distributed lock
first" pattern into one registration — each tick acquires a named `IDistributedLock`
and runs the delegate only when the lock is held:

```csharp
services.AddPubSoftFencedWorker("reconcile-sweep", async (ctx, ct) =>
{
    // ctx.FencingToken is non-null on fencing-capable locks (Redis) --
    // pass it to the protected resource so stale writers are rejected.
    await SweepAsync(ctx.FencingToken, ct);
}, o =>
{
    o.Interval = TimeSpan.FromMinutes(5);
    o.LockExpiry = TimeSpan.FromMinutes(10); // must outlive the slowest tick
});
```

- `WaitTimeout` defaults to zero — a held lock **skips the tick** (correct sweep semantics); it never queues work behind another instance.
- Tick failures are logged and the loop continues; `MaxExecutionTime` cancels an over-running tick.
- `IFencedExecutor` is registered alongside and can be injected directly for lock-guarded work inside scheduled jobs or ad-hoc call sites. Direct `TryExecuteAsync` calls default to no-wait as well — pass a finite `waitTimeout` or `Timeout.InfiniteTimeSpan` to opt into blocking instead of skipping.
- Requires an `IDistributedLock` registration (in-process for single hosts, `PubSoft.Caching.Redis` for multi-instance).

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `FencedWorkerServiceCollectionExtensions` `SchedulerServiceCollectionExtensions`
- `PubSoft.Scheduling`: `ExecutorRegistry` `FencedExecutor` `FencedWorkContext` `FencedWorkerHostedService` `FencedWorkerOptions` `IExecutorRegistry` `IFencedExecutor` `IJobExecutor` `IResultProcessor` `IResultProcessorRegistry` `IStateStore` `JobExecutionContext` `JobMisfirePolicy` `JobResult` `JobRetryPolicy` `LoggingResultProcessor` `MemoryStateStore` `ResultProcessorRegistry` `ScalarStringJsonConverter` `ScheduleMask` `ScheduleMasks` `ScheduledJob` `SchedulerEngine` `SchedulerHostedService` `SchedulerOptions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftFencedExecutor` |
| `AddPubSoftFencedWorker` |
| `AddPubSoftScheduler` |

**(options & records)**

`BackoffFactor`, `DelayMs`, `DistributedLocking`, `DistributedLockLease`, `Enabled`, `ErrorDelay`, `ErrorMessage`, `ExecutedAt`, `ExecutorConfig`, `ExecutorType`, `FencingToken`, `InitialDelay`, `Interval`, `IsMisfireRecovery`, `LockExpiry`, `LockKey`, `LoopInterval`, `MaxAttempts`, `MaxConcurrentJobs`, `MaxDelay`, `MaxExecutionTime`, `Metadata`, `MisfirePolicy`, `MisfireWindow`, `PreventOverlap`, `ResultProcessorConfig`, `ResultProcessors`, `Retry`, `Retryable`, `RunOnStartup`, `Schedule`, `ScheduledTime`, `StartedAtUtc`, `StatusCode`, `Success`, `Timeout`, `WaitTimeout`

<!-- pubsoft:api-surface:end -->

## Verification

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~SchedulingTests
bash scripts/verify-package-consumer.sh
```

