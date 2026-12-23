---
purpose: PubSoft.Scheduling 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Scheduling

[English](README.md) | **简体中文**

`PubSoft.Scheduling` 是 Generic Host 后台调度器，带显式执行器与结果处理器契约。核心包无 ASP.NET/EF Core/Redis 依赖。提供显式 opt-in 的分布式租约（经宿主锁抽象）与压缩式 misfire 恢复；持久化状态仍需持久化 `IStateStore`。

## 注册

注册调度器、job 配置与单例执行器/处理器：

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

`AddPubSoftScheduler` 注册 hosted worker 与 `MemoryStateStore`（宿主已注册其他 `IStateStore` 时除外）。多副本部署设 `SchedulerOptions.DistributedLocking = true`——每个到期 job 经宿主 `IDistributedLock`（Redis 实现在 `PubSoft.Caching.Redis`）抢 `pubsoft:sched:{jobName}` 锁；开启但无锁注册时全部跳过（fail-closed 而非静默并发）。锁只提供互斥而非每 tick 仅执行一次：一个实例上快速完成并释放的 job，可能被 tick 稍晚到达的另一实例就同一发生点再次获取执行。因此 executor 必须按调度发生点幂等；发生点级 exactly-once 刻意不在保障范围。`DistributedLockLease`（默认 5min）必须覆盖最长执行、重试以及 result state 写入。PubSoft 刻意不自动续租——续租会掩盖卡死 job，并把已丢失的正确性边界无限延长。获取到的锁句柄实现 `IFencedLockHandle` 时，其 fencing token 会通过 `JobExecutionContext.FencingToken` 暴露给 executor；受保护资源必须校验该 token，因为 lease 到期本身无法召回已在执行的旧持有者。租约会一直持有到 result state 写完，随后 best-effort 释放。job 名大小写不敏感唯一；每个配置的 executor/processor 名运行时须可解析。executor 与 processor 为单例——保持线程安全，需要 DbContext 等 scoped 工作时用 `IServiceScopeFactory`。

## 排程位掩码

`ScheduleMasks` 提供 interval/daily/weekly 助手。`ScheduleMask` 是六字段日历位掩码：秒、分、时、月内日、月、星期。所有选中字段都须匹配。匹配使用所供 `DateTimeOffset` 的字段与偏移——提供 scheduler 的 `TimeProvider`/时钟时显式选择预期时区。

```csharp
var everyTenMinutes = ScheduleMasks.EveryMinutes(10);
var weekdaysAtNine = new ScheduleMask(
    seconds: 1UL, minutes: 1UL, hours: 1U << 9,
    daysOfMonth: 0xFFFFFFFE, months: 0x1FFE,
    daysOfWeek: (byte)((1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Tuesday)
        | (1 << (int)DayOfWeek.Wednesday) | (1 << (int)DayOfWeek.Thursday)
        | (1 << (int)DayOfWeek.Friday));
```

按当前时间戳轮询匹配；默认（`JobMisfirePolicy.Ignore`）进程停止期间错过的匹配时间重启后不补跑。引擎不实现 cron 解析或超出所供时间戳偏移的夏令时策略。

从配置绑定 job（`AddPubSoftScheduler(IConfiguration)`）时，`Schedule` 接受一个 interval 快捷键或六个位掩码字段——二者不可混用：

```json
"Schedule": { "EveryMinutes": 5 }
"Schedule": { "Seconds": 1, "Minutes": 1, "Hours": 16777215,
              "DaysOfMonth": 4294967294, "Months": 8190, "DaysOfWeek": 127 }
```

`EverySeconds` / `EveryMinutes` / `EveryHours` 映射到 `ScheduleMasks` 助手，是推荐写法——`"Minutes": 1` 这类裸掩码选中的是**第 0 分**，不是"每分钟"，肉眼无法 review。未知键、标量 cron 字符串、`Cron` 键、快捷/位掩码混用一律在绑定时显式报错。启动时 hosted service 会打印每个 job 解码后的 schedule（`ScheduleMask.Describe()`，形如 `seconds={0} minutes=* hours=* ...`），并在"受限窗口内每秒触发"这种经典误配上告警。

`ExecutorConfig`/`ResultProcessorConfig` 负载中的标量值仅当转换能无损往返时才重定型：`"401"` 会变成 JSON 数字供 `ExpectStatusCodes` 这类类型化成员使用，而 `"007"`、`"+123"` 保持字符串。字符串成员（header 值、模板参数）接受这些重定型 token 并还原原文——配置的 `"8000"` 最终到达的仍是字符串 `"8000"`。消费方反序列化这些 payload 必须使用包级 `JsonSerializerContext`——它们自带 `ScalarStringJsonConverter`；未注册该 converter 的自定义 `JsonSerializerOptions` 会重新引入数字 token 失败。

## 执行与状态

引擎运行匹配当前时间戳的启用 job，受 `MaxConcurrentJobs` 限制。executor 异常成为通用失败 `JobResult`；配置的结果处理器随后顺序执行，处理器失败记日志但不阻止后续处理器或状态更新。宿主取消传播至 executor 与 processor。

job 级执行控制：

- `PreventOverlap`（默认 `true`，仅进程内）——同名 job 上一轮仍在**本实例**执行时，本次到点跳过；多副本部署仍需外部 lease；跳过仅记日志，不覆盖已存的 last result
- `Timeout`——单次尝试超时，协作式：到期向尝试发出取消，executor 响应后产生 `408` 失败结果（宿主关闭仍然立即取消；不响应令牌的 executor 不会被强杀）
- `Retry`——有界指数退避（`MaxAttempts`/`InitialDelay`/`BackoffFactor`/`MaxDelay`）。重试覆盖：抛出的异常、job 超时、以及 `Retryable = true` 的失败结果。**未标 `Retryable` 的失败结果是终态**——executor 须按失败逐个 opt-in，防止持久性错误被重试掩盖

```csharp
options.Jobs.Add(new ScheduledJob
{
    Name = "rollup", ExecutorType = "rollup",
    Schedule = ScheduleMasks.EveryMinutes(10),
    Timeout = TimeSpan.FromMinutes(5),
    Retry = new JobRetryPolicy { MaxAttempts = 3, InitialDelay = TimeSpan.FromSeconds(2) }
});
```

重试是单次到点内的延迟兜底，不替代幂等设计；重试会整体重跑 `ExecuteAsync`——attempt 内的工作须保持幂等。


`JobMisfirePolicy.FireOnce` 是按 job 显式开启的恢复策略。当前 tick 非精确匹配时，引擎找该 tick 之前最近一次计划发生点；若它仍在 `SchedulerOptions.MisfireWindow`（默认 5 分钟，上限 7 天）内，且已存 last result 的 `ScheduledTime` 更旧，则只补跑这一次，并置 `JobExecutionContext.IsMisfireRecovery = true`；更早的错过发生点压缩进这一次，不逐个回放。启用分布式锁时，租约内会复查水位线。恢复要求存在一次引擎写入的历史结果——从未执行过的 job 无可信水位线；内存状态也无法跨进程重启恢复。状态写失败可能导致下一次评估重复副作用，因此 misfire job 仍必须幂等。引擎另按 job 名持有进程内 misfire 水位，快路径可跳过状态存储读取：同一进程生命周期内，job 名共享其水位生命周期。若宿主显式回退持久化状态或刻意将同名任务重建为新生命周期，内存水位可领先于存储并抑制存储本可触发的补跑——进程内复用同名 job 应视为同一逻辑任务，重置状态时须重启进程。

默认 `MemoryStateStore` 进程内且易失——last result 保留 7 天，custom state 支持可选过期。容量有界；读取或写入压力时回收过期项，回收后仍满则拒绝新增 key。没有后台过期扫描，未再访问的过期项可能保留至容量压力或实例释放。适合开发或可接受重启丢状态的单进程部署。它同时是租户盲的：全进程单一键空间在所有 ambient 租户下共享，多租户宿主即使不求持久化也必须用 EF Core 存储。持久化用 `PubSoft.Scheduling.EntityFrameworkCore` 并按生产 provider 验证。持久化本身仍不提供原子读改写，也不能让外部副作用 exactly-once；它只让 lease/misfire 水位线跨重启存活。

## 护栏 Worker（Fenced Worker）

`AddPubSoftFencedWorker` 把"定时件先拿分布式锁再跑"的样板收口为一次注册——每个 tick 先获取具名 `IDistributedLock`，拿到锁才执行委托：

```csharp
services.AddPubSoftFencedWorker("reconcile-sweep", async (ctx, ct) =>
{
    // Redis 锁下 ctx.FencingToken 非空——传给被保护资源以拒绝过期写者
    await SweepAsync(ctx.FencingToken, ct);
}, o =>
{
    o.Interval = TimeSpan.FromMinutes(5);
    o.LockExpiry = TimeSpan.FromMinutes(10); // 必须长于最慢一次 tick
});
```

- `WaitTimeout` 默认为零——锁被占用即**跳过本 tick**（sweep 语义正确态），不会在别的实例后排队。
- tick 异常记日志后循环继续；`MaxExecutionTime` 会取消超时 tick。
- `IFencedExecutor` 同步注册，可直接注入用于调度 job 内或临时调用点的锁保护执行。直接调 `TryExecuteAsync` 同样默认不等待——要阻塞需显式传 `waitTimeout` 或 `Timeout.InfiniteTimeSpan`。
- 需先注册 `IDistributedLock`（单实例用进程内锁，多实例用 `PubSoft.Caching.Redis`）。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `FencedWorkerServiceCollectionExtensions` `SchedulerServiceCollectionExtensions`
- `PubSoft.Scheduling`: `ExecutorRegistry` `FencedExecutor` `FencedWorkContext` `FencedWorkerHostedService` `FencedWorkerOptions` `IExecutorRegistry` `IFencedExecutor` `IJobExecutor` `IResultProcessor` `IResultProcessorRegistry` `IStateStore` `JobExecutionContext` `JobMisfirePolicy` `JobResult` `JobRetryPolicy` `LoggingResultProcessor` `MemoryStateStore` `ResultProcessorRegistry` `ScalarStringJsonConverter` `ScheduleMask` `ScheduleMasks` `ScheduledJob` `SchedulerEngine` `SchedulerHostedService` `SchedulerOptions`

## 验证

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~SchedulingTests
bash scripts/verify-package-consumer.sh
```
