---
purpose: PubSoft outbox/inbox 抽象的 EF Core 持久化提供器
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---
# PubSoft.Messaging.Outbox.EntityFrameworkCore

[English](https://github.com/pubsoft-cn/pubsoft/blob/main/src/messaging/PubSoft.Messaging.Outbox.EntityFrameworkCore/README.md) | **简体中文**

`PubSoft.Messaging.Outbox` 的 EF Core 持久化提供器：基于宿主 `PubSoftDbContext` 的存储、发布器、inbox 回执处理器与有界保留清理。抽象、调度机器、worker 与投递语义见 [`PubSoft.Messaging.Outbox` README](../PubSoft.Messaging.Outbox/README.zh-CN.md)；本包是把它们绑定到 EF Core 的集成带实现。

## 范围与保障

- outbox 行与业务状态落同一数据库（宿主选择时可同事务）——发布写入的原子性边界是宿主的 `SaveChanges` 调用，语义详见抽象包文档。
- 本包一切内容按设计绑定 EF Core。自定义非 EF 存储直接实现抽象包接口即可，永远不需要依赖本包。

## 接入

宿主的 `PubSoftDbContext` 必须把 outbox 模型与业务实体配置在同一上下文：

```csharp
using PubSoft.Messaging.Outbox.EntityFrameworkCore;

protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftOutbox();
    modelBuilder.Entity<Order>().HasKey(order => order.Id);
}
```

注册提供器，然后显式 opt-in worker：

```csharp
// 必需：outbox 行使用客户端分配的 Snowflake long 主键——
// 每个副本注册一个共享生成器（workerId 必须唯一，0-31）。
services.AddPubSoftIdGenerator(workerId);

services.AddPubSoftOutbox<AppDbContext>(options =>
{
    options.BatchSize = 50;
    options.MaxAttempts = 5;
});
services.AddScoped<IOutboxDispatcher, BillingDispatcher>();
services.AddPubSoftOutboxWorker();
```

`AddPubSoftOutbox<TDbContext>` 在 `TDbContext` 上注册 `IOutboxPublisher`、`IOutboxStore`、`IInboxMessageProcessor`、`IOutboxDeadLetterOperations`、`EfCoreInboxConsumerStatusQuery<TDbContext>` 与 dispatch processor。id-generator 依赖是别名感知的：宿主已注册的具体 `SnowflakeIdGenerator` 会被自动复用（永不创建、永不猜测），显式注册的 `IIdGenerator` 恒优先，缺失注册则以装配指引失败而非裸解析错误。worker 与 dispatcher 仍是 opt-in——worker 语义、租户作用域与序列化配置见抽象包 README。

## 运维查询、水位与受控 requeue

`IOutboxDeadLetterOperations` 是 metadata-first。列表页绝不携带 payload；payload 查看是独立操作，因为载荷可能含业务敏感数据。所有操作默认限定当前租户分区（`TenantId` 为 null 时是 host 分区）。跨租户运维可见性必须显式传 `includeAllTenants`；未显式 opt-in 时，缺失行与跨租户行刻意不可区分。

```csharp
var page = await deadLetterOperations.QueryDeadLettersAsync(new OutboxDeadLetterQuery
{
    EventType = "orders.order-placed.v1",
    Take = 50
}, cancellationToken);

var counts = await deadLetterOperations.GetCountsAsync(cancellationToken: cancellationToken);

// 高权限运维路径——只能暴露在宿主授权之后。
var payload = await deadLetterOperations.GetPayloadAsync(messageId, cancellationToken: cancellationToken);

var result = await deadLetterOperations.RequeueAsync(
    messageId,
    reason: "operator reviewed poison payload after consumer fix",
    cancellationToken: cancellationToken);
```

requeue 是受控操作，不是 replay 自动化：一个显式 id、仅允许 `DeadLetter` 状态、一次条件原子迁移到 `Pending`，且必须给有界运维原因。行上记录 `RequeueCount`、`LastRequeuedAt` 与 `LastRequeueReason`；`AttemptCount` 为新的投递回合归零，而 `LastErrorCode` 保留为上一失败回合的证据。下一次 worker 轮询可正常认领该行。原因会作为持久元数据随列表页返回，因此只写运维事实，绝不粘贴 payload、密钥或个人数据。操作者授权以及动作周围的业务审计 hook 仍归宿主。

`EfCoreInboxConsumerStatusQuery<TDbContext>` 从已提交 inbox receipt 读取持久成功处理水位：

```csharp
var watermarks = await inboxStatusQuery.GetWatermarksAsync(
    "orders-consumer",
    cancellationToken: cancellationToken);
```

结果按租户分区分组；消费者没有可见 receipt 时返回空集——查询不会编造合成零水位。`ProcessedCount` 与 `LastProcessedAtUtc` 是运维进度原语，不是领域特定的新鲜度 SLO。水位受 receipt 保留窗口约束，因为它从幸存 receipt 派生：`InboxRetentionCleanup` 可让不活跃消费者退化为空集。不要把它当单调高水位表解释。

schema 迁移由宿主拥有且对存量 outbox 表必需：`PubSoftOutboxMessages` 新增 `RequeueCount`（非空整数，存量行为零）、可空 `LastRequeuedAt` 与可空 `LastRequeueReason`（`varchar(256)`）。`LastRequeuedAt` 是保存 UTC ticks 的 `bigint`，与 provider 现有时间戳表示一致。即使列为 null，EF insert 也会携带这些映射列，因此必须先迁移再部署升级后的 provider。

canonical MySQL 形态 additive migration：

```sql
ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeueReason` varchar(256) NULL;
ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeuedAt` bigint NULL;
ALTER TABLE `PubSoftOutboxMessages` ADD `RequeueCount` int NOT NULL DEFAULT 0;
```

按每个数据库先把迁移执行完，再把升级后的 worker/host 指向该库。旧二进制兼容这些 additive 列，因此滚动部署的安全顺序是先 schema、后升级 worker/host。

## 选项

见抽象包的 `OutboxOptions`——本提供器原样消费同一选项对象。

## 宿主剩余责任

- outbox/inbox 表的数据库迁移仍是宿主责任——模型配置只负责映射。
- 死信检查与重放是运维关切，本包刻意不做自动化。
- 保留删除从不隐式调度；`InboxRetentionCleanup<TDbContext>` 是宿主按自己节奏调用的显式有界原语。

## 公开 API 面

_由包的公共 API 面生成（PublicApiAnalyzers 强制）。_

- `Microsoft.Extensions.DependencyInjection`: `OutboxEntityFrameworkCoreServiceCollectionExtensions`
- `PubSoft.Messaging.Outbox.EntityFrameworkCore`: `EfCoreInboxConsumerStatusQuery<TDbContext>` `EfCoreInboxMessageProcessor<TDbContext>` `EfCoreOutboxDeadLetterOperations<TDbContext>` `EfCoreOutboxPublisher<TDbContext>` `EfCoreOutboxStore<TDbContext>` `InboxRetentionCleanup<TDbContext>` `OutboxModelBuilderExtensions`

机器维护的完整公开 API 面以 [English README](README.md) 中的生成块为准；本地化页面不复制机器块，避免双语漂移。
