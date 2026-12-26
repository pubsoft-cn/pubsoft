---
purpose: PubSoft outbox/inbox 抽象的 EF Core 持久化提供器
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-23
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

`AddPubSoftOutbox<TDbContext>` 在 `TDbContext` 上注册 `IOutboxPublisher`、`IOutboxStore`、`IInboxMessageProcessor` 与调度处理器。id 生成器依赖是别名感知的：宿主已注册的具体 `SnowflakeIdGenerator` 被自动复用（永不创建、永不猜测），显式注册的 `IIdGenerator` 恒优先，全无注册时失败并给出装配指引而非裸解析错误。worker 与 dispatcher 保持 opt-in——worker 语义、租户作用域与序列化器配置见抽象包 README。

## 选项

见抽象包的 `OutboxOptions`——本提供器原样消费同一选项对象。

## 宿主剩余责任

- outbox/inbox 表的数据库迁移仍是宿主责任——模型配置只负责映射。
- 死信检查与重放是运维关切，本包刻意不做自动化。
- 保留删除从不隐式调度；`InboxRetentionCleanup<TDbContext>` 是宿主按自己节奏调用的显式有界原语。

## 公开 API 面

_由 `PublicAPI.Unshipped.txt` 生成（PublicApiAnalyzers 强制）。_

- `Microsoft.Extensions.DependencyInjection`: `OutboxEntityFrameworkCoreServiceCollectionExtensions`
- `PubSoft.Messaging.Outbox.EntityFrameworkCore`: `EfCoreInboxMessageProcessor<TDbContext>` `EfCoreOutboxPublisher<TDbContext>` `EfCoreOutboxStore<TDbContext>` `InboxRetentionCleanup<TDbContext>` `OutboxModelBuilderExtensions`

<!-- pubsoft:api-surface:start -->
<!-- pubsoft:api-surface:end -->
