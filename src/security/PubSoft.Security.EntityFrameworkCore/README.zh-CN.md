---
purpose: PubSoft.Security refresh 轮换与吊销态的可选 EF Core 持久化
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-11-11
---

# PubSoft.Security.EntityFrameworkCore

基于宿主 DbContext 的 `IRefreshTokenFamilyStore`、`ITokenDenylist` 与 `ISubjectRevocationEpochStore` 持久化实现——面向"重启不能丢轮换/吊销态、且（暂时）没有 Redis"的部署。

## 范围与保障

- refresh consume 路径是单条原子条件 `UPDATE`（同一语句内 `NOT EXISTS` 查吊销表）——跨实例并发消费恰好只有一个胜者，与 `RedisRefreshTokenFamilyStore` 的 Lua 同语义。
- 吊销族写入标记行；consume 更新在同一语句内复查——吊销永远赢竞态。
- denylist 只存 token id（哈希）不存原 token；`IsDeniedAsync` 仅匹配未过期条目。
- 吊销纪元是行级单调比较交换：回退写入为 no-op，并发前向写在竞争副本间恒收敛到更晚纪元——更小的纪元永不可能胜出从而让已被杀死 token 复活。
- fail-closed 边界：token id/hash、subject、reason 在落库前做长度校验；同一 token id 的重复吊销是幂等 upsert，与 memory/Redis store 同语义——吊销重试不会因为“吊销已成功”而失败。
- 权限授予与角色数据范围经宿主 `PubSoftDbContext` 持久化——租户赋值与范围过滤器来自基座 context；`ReplaceRoleGrantsAsync` 是角色授权集合的全量替换而非合并。

## 接入

```csharp
// 宿主 DbContext
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.ConfigurePubSoftSecurityState();
}

// 注册（宿主 DbContext 与 IIdGenerator 须先注册）
services.AddDbContext<AppDbContext>(/* provider */);
services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(workerId));
services.AddPubSoftEfCoreRefreshTokenFamilyStore<AppDbContext>();
services.AddPubSoftEfCoreTokenDenylist<AppDbContext>();
services.AddPubSoftEfCoreSubjectRevocationEpochStore<AppDbContext>();
services.AddPubSoftRefreshTokenFamilyService();

// 权限授予与角色数据范围（opt-in，需 PubSoftDbContext）
services.AddPubSoftEfCorePermissionGrantProvider<AppDbContext>();
services.AddPubSoftEfCorePermissionGrantManager<AppDbContext>();
services.AddPubSoftEfCoreRoleDataScopeProvider<AppDbContext>();
```

```csharp
// 权限/范围表是 opt-in 模型配置
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftPermissionGrants();
    modelBuilder.ConfigurePubSoftRoleDataScopes();
}
```

## 选项

无独立 options——边界在各契约自身 options 内（`RefreshTokenFamilyOptions`）。实体列长：`TokenHash`/`FamilyId` 64、`TokenId` 128、`SubjectKey` 256、`Subject`/`Reason` 256。时间戳以 UTC ticks（`bigint`）落库，使过期比较在任何 provider 上都可翻译，包括 SQLite 这类无原生时间排序能力的 provider。

## 宿主侧剩余职责

- schema 归宿主：在 `OnModelCreating` 调 `ConfigurePubSoftSecurityState` 并自建迁移——包不自动建表。
- 权限/数据范围表为 opt-in：仅注册永不映射——`OnModelCreating` 内配置加宿主自有迁移缺一不可。
- 保留清理：过期行不自动删除（不同于 Redis TTL）——自行调度两个 store 的 `PruneExpiredAsync`。
- 原子 consume 依赖 provider 默认隔离级下的单条 `UPDATE ... WHERE`，不依赖显式事务；宿主重试策略应按普通写操作对待。
- 多实例横向扩展时 `PubSoft.Security.Redis` 仍是更低延迟的共享 store——EF 是"重启不丢"的选项，不是高吞吐选项。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `SecurityEntityFrameworkCoreServiceCollectionExtensions`
- `PubSoft.Security.EntityFrameworkCore`: `EfCorePermissionGrantManager<TDbContext>` `EfCorePermissionGrantProvider<TDbContext>` `EfCoreRoleDataScopeProvider<TDbContext>` `PermissionGrantModelBuilderExtensions` `RoleDataScopeModelBuilderExtensions`

<!-- pubsoft:api-surface:start -->
_Generated from `PublicAPI.Unshipped.txt` (enforced by PublicApiAnalyzers)._
<!-- pubsoft:api-surface:end -->
