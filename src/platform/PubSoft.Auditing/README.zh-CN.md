---
purpose: PubSoft.Auditing 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.Auditing

[English](README.md) | **简体中文**

框架无关的审计原语——无 ASP.NET Core 与 EF Core 依赖。两条写入路径汇聚到同一 sink 管线：

## 写入路径选择

只需要业务语义证据（“改密发生了”“管理员改了配置”）时用 `IAuditLogWriter`；需要把业务语义与 EF 实体变更捕获并入同一条不可变操作快照时用 `IAuditScope`。

`IAuditScope` 是由入口拥有生命周期的可变 unit-of-work，不是入口中立的 ambient 服务。每次操作必须有且只有一个入口所有者负责初始化、执行、finalize，并在周围 DI scope dispose 前写入 snapshot。HTTP middleware 只是内建的 HTTP owner；消息消费、job、CLI 与测试宿主需要自己的 owner 或 `AuditOperationExecutor`。未初始化或已 finalize 后继续写入会 fail-fast——静默丢失只会掩盖集成缺陷。显式配置 `Enabled = false` 则不同：生命周期校验仍然保留，但捕获方法在此之后成为惰性 no-op，`Finalize` 返回 null。


## 请求 scope 审计

`AuditScope` 跟踪一次操作的审计上下文：`SetBusiness` 设业务语义（category/action/target/detail）、`MarkFailure` 标记失败、有界 `AuditChangeCollector` 收集实体变更——默认只记变更字段名，值采集需显式 opt-in 且敏感字段脱敏。`Finalize` 产出 `AuditRequestSnapshot` 交给宿主的 `IAuditSnapshotSink`。`AuditRequestContext.TraceId` 把调用方提供的 W3C trace id 透传到 sink——middleware 从 ambient `Activity` 填充。

## 手动业务审计

`IAuditLogWriter.WriteAsync(AuditLogEntry)` 在请求 scope 之外写业务语义审计项——登录、改密、管理员操作：

```csharp
await writer.WriteAsync(new AuditLogEntry(
    new AuditBusinessContext("Auth", "PasswordReset", "User", "42", detail: "via admin"),
    new AuditActorContext("7", "admin", IsAdministrator: true),
    Success: true,
    Metrics: new Dictionary<string, string> { ["retries"] = "0" }));
```

`Metrics` 按键序并入 `Detail`（16 KiB 上限）。手动与请求 scope 审计共用同一 sink、表、保留期与归档行为。条目优先取 `AuditLogEntry.TraceId` 显式值，否则回落 ambient `Activity` 的 trace id——消息消费方可显式回填上游 trace 维持端到端关联。

## 非 HTTP 操作审计

`AuditOperationExecutor` 是单条消息/job/CLI unit-of-work 的标准 owner。把它注册进同一 scoped 审计管线，并把业务体放入 executor：

```csharp
services.AddPubSoftAuditOperationExecutor();

await executor.ExecuteAsync(
    new AuditOperationContext(
        AuditEntryPoints.Message,
        operationName: "orders.order-placed.v1",
        actor: new AuditActorContext("integration", "orders-consumer"),
        correlationId: message.CorrelationId),
    async cancellationToken =>
    {
        await HandleMessageAsync(cancellationToken);
    },
    cancellationToken);
```

调用方仍拥有外层逐消息/逐任务 DI scope；executor 解析该 scope 内的 `IAuditScope`，在业务体前初始化，异常时标记操作失败，exactly-once finalize，并在返回前写入非空 snapshot。因此 transport ack 必须排在 `ExecuteAsync` 完成之后。`OperationCanceledException` 以 `OperationCanceled` failure code 记录，但原 cancellation 仍会逃逸，shutdown/retry 语义仍归 transport。其他业务异常同样始终占主导，审计失败不得改变其分类。snapshot 写失败默认 best-effort；只有显式选择 `SinkFailureMode = FailOperation` 时才让 otherwise-successful 操作失败。executor 是逐操作显式 opt-in，因此操作本身默认就是证据：即使成功 handler 没有追加业务/实体证据，也会落一行携带 entrypoint、operation、actor 与 correlation 元数据的审计。只有高频操作明确希望继承 HTTP 式 evidence-free success suppression 时，才设置 `AlwaysEmitOperationAudit = false`；disabled scope 无论如何都不产行。

inbox 去重的组合位置是契约的一部分，因为 executor 自身没有 dedup 感知。包住整个 `ProcessOnceAsync` 调用时，admission+processing 被视为同一次操作；只包住 handler callback 时，已 receipt 的重复投递根本到不了 executor。默认 always-emit 姿态下，这个组合位置也决定重复投递是否留下 operation 行。两种位置下，回滚后的重投都可能再产一行，因为审计写刻意不并入业务事务。strict sink 失败也不会制造 exactly-once 审计重试：如果业务事务已提交，重投会被 receipt 为重复；按组合位置不同它可能留下 operation-only 行，但不会重跑业务 handler，也不会重建业务/实体证据。业务体返回前必须完成自己拥有的数据库 unit-of-work。尤其要注意：内建 inbox processor 会在 handler callback 返回后才做最终 `SaveChanges`；如果业务变更只会在那次保存中落库，把 executor 嵌在 callback 内就会过早 finalize。应在 consumer 入口包住/装饰 processor 调用，或让 handler 在返回前完成自己的显式 save boundary。

`TraceId` 会按 W3C trace id 校验；`CorrelationId` 是独立的不透明传播令牌，因为 outbox correlation 不要求 W3C 形态——此类值应放入 correlation 字段，而不是削弱 trace 字段。租户归因来自外层 DI scope 中已经建立的 ambient tenant context；executor 不推断、也不信任 producer 声称的租户元数据。executor 刻意不激活/flush SaveChanges boundary，也不承诺 commit-aware audit：snapshot 仍是与 HTTP 审计同一边界的 change-intent 证据。


## Actor 归因

`IAuditActorAccessor` 为 opt-in——宿主把 claims 映射为 actor 身份，默认不做任何推断。`PubSoft.AspNetCore` 提供 `AddCurrentSubjectAuditActor()`——把 `ICurrentSubjectAccessor` 桥接为 `AuditActorContext`，已解析 subject 的宿主零映射代码。

## 敏感字段

实体属性值在两种情况会被脱敏：`SensitiveProperties` 名字匹配，或属性上标注
`[AuditSensitive]` —— 特性是声明式路径、选项是批量/覆盖路径，任一命中即在
捕获的新旧值写 `[REDACTED]`。脱敏需要 `CaptureValues = true`。

## 边界

collector 容量满时整批拒绝而非静默截断。持久化（`EfCoreAuditSnapshotSink`、`AuditRetentionCleanup`、`ArchiveStartedBeforeAsync`）在 `PubSoft.Auditing.EntityFrameworkCore`；Outbox 转发在 `PubSoft.Auditing.Outbox`；HTTP 捕获中间件在 `PubSoft.AspNetCore`（`UsePubSoftAudit`）。
