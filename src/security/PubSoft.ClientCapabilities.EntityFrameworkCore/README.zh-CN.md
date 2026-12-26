---
purpose: client 能力矩阵的 EF Core 持久化——宿主迁移 grant 表，写路径缓存失效。
audience: 接入宿主开发者、评审者
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities.EntityFrameworkCore

client 能力矩阵的 EF Core 持久化：宿主迁移 grant 表、写期校验、写路径缓存失效——安全收紧型变更不被评估器缓存 TTL 延迟。

> 文档对：本文件（zh-CN）+ `README.md`（en，同章节顺序）。

## 范围与保证

- **schema 宿主所有**：存储自身不建任何结构。在宿主 DbContext 映射表并自持迁移——与所有 PubSoft EF 状态提供器同一契约。
- **写期校验**：`UpsertAsync` 持久化前校验 grant 形状，畸形数据永不经一等路径入仓。
- **宽松读取 fail-closed**：一等路径之外编辑的行（手工 SQL、遗留数据）宽松解析——畸形 JSON 降级为空名单，而空动作名单在评估时全拒。读侧永不击垮执行面，也永不把闸门掀开。
- **写路径失效**：upsert 与 delete 在同一操作中移除受影响 client 的缓存条目（注册 `ICache` 时），停用或删除秒级生效而非苦等缓存寿命。失效失败不致命——陈旧条目在 TTL 内自然过期，TTL 正是为此窗口存在。
- **整行替换**：`UpsertAsync` 按 clientCode 原子替换 grant；部分更新由调用方 read-modify-write，并发语义保持显式。

## 装配

```csharp
// 宿主 DbContext：
protected override void OnModelCreating(ModelBuilder modelBuilder)
    => modelBuilder.ConfigurePubSoftClientCapabilityState();
// 然后经宿主自持迁移添加 PubSoftClientCapabilityGrants 表

services.AddDbContext<MyDbContext>(...);
services.AddPubSoftMemoryCache();      // 或 Redis——参与写路径失效
services.AddPubSoftEfCoreClientCapabilityStore<MyDbContext>();
services.AddPubSoftClientCapabilities();
```

新行 id 需要注册 `PubSoft.Core.IIdGenerator`（snowflake）。

## 选项

存储消费 `ClientCapabilityOptions.CacheKeyPrefix` 做失效——与评估器保持一致（一处配置，两处共消费）。

## 宿主残留责任

- **迁移宿主自持**——表形状只映射，不自动创建。
- **管理面**——存储之上的 CRUD 端点/UI 是宿主（或控制面）的表面；本包提供它们应汇入的写路径，使校验与失效不可被绕过。
- **多租户**——表仅按 clientCode 键控；租户级矩阵是 adoption 实证后的演化项。

## Public API 面

由 `PublicAPI.Unshipped.txt` 生成——经 DocsTool 同步再生成。
