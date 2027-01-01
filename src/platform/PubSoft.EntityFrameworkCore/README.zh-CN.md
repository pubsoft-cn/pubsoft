---
purpose: PubSoft.EntityFrameworkCore 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.EntityFrameworkCore

[English](README.md) | **简体中文**

`PubSoft.EntityFrameworkCore` 是基于 `PubSoft.Domain` scope/软删契约的可选 EF Core 10 适配器。无 ABP 依赖。包含 `PubSoftDbContext`、scope 安全仓储、scoped 工作单元注册、`IgnoreScopeFilters()`、有界查询诊断与可选的 `PubSoft.Auditing` pre-save 捕获钩子。

## Scope 过滤器

`PubSoftDbContext` 为 `IMultiTenant`/`IMemberScoped`/`ISoftDelete` 实体注册命名过滤器。过滤表达式读取 context 实例属性——缓存的 EF model 不会固化首个创建它的 context 的 scope。

- 租户过滤将 `TenantId` 匹配 `ITenantContext.TenantId`；当前租户为 null 时只看到 TenantId 为 null 的行
- 成员过滤为 fail-closed：`IMemberScopeContext.IsMemberScoped` 为 true 但当前 member ID 为空时，查询匹配空结果集而非静默放宽；`IsMemberScoped` 为 false 时才不按成员限制
- `IgnoreScopeFilters()` 只关闭租户+成员过滤，软删过滤保持
- `IgnoreQueryFilters()` 关闭全部命名过滤器——会暴露已删行，仅限明确的审计/恢复路径

跨租户查找且仍要隐藏已删行时用 `query.IgnoreScopeFilters()`——不要换成 EF 无参 `IgnoreQueryFilters()`。

宿主构造其 `DbContext` 时提供当前租户/成员 context 实现。典型派生 context 把契约传给基类构造并暴露 `DbSet`：

```csharp
public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    ITenantContext tenant,
    IMemberScopeContext memberScope)
    : PubSoftDbContext(options, tenant, memberScope)
{
    public DbSet<Order> Orders => Set<Order>();
}
```

仓储与工作单元注册为 scoped，与宿主 scoped `DbContext` 共享：

```csharp
services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
services.AddPubSoftRepository<Order, long, AppDbContext>();
services.AddPubSoftUnitOfWork<AppDbContext>();
```

`IRepository<TEntity, TKey>` 契约在 `PubSoft.Domain`；`IEfCoreRepository` 额外暴露 `DbSet<TEntity>`。`FindAsync` 用带过滤的主键查询并校验 tracked 实例的当前 scope——此前经显式绕过过滤器加载的行不会被普通查找返回。键查找目前仅支持单列主键。仓储 update/delete 拒绝活动 scope（非空租户/成员）之外的实体实例。

## 保存行为

新增 `IMultiTenant` 实体缺 `TenantId` 时自动赋值当前租户；显式设置的租户 ID 保留。删除 `ISoftDelete` 实体转为 `IsDeleted = true` + UTC `DeletionTime`；非软删实体保留 EF 正常删除。对已软删行再删会抛异常——否则转换会重复成一次空 UPDATE 而调用方计数谎报成功；物理 purge 必须显式绕过管道：`IgnoreQueryFilters().Where(/* IsDeleted 且重申归属谓词 */).ExecuteDeleteAsync()`。同步/异步 `SaveChanges` 路径一致。

可选 `ISaveChangesHook` 在租户赋值之后、软删转换之前的两条保存路径上执行；可检查或暂存原始变更意图，抛异常则不调 `SaveChanges`。钩子为同步且不得做 I/O。`AddPubSoftSaveChangesHook<TDbContext, THook>()` 注册 scoped。


审计变更捕获、持久化、查询与保留清理已迁至 `PubSoft.Auditing.EntityFrameworkCore` 提供器包——见其 README。上述 `ISaveChangesHook` 原语即其插入点。
## 可重试事务

`EfCoreTransactionExecutor` 把一个 scoped `DbContext` 操作包进显式 EF `IDbContextTransaction`，并经 provider 的 EF execution strategy 执行。边界刻意收窄：单 DbContext、单数据库事务；不支持 ambient `TransactionScope`，也不承诺分布式/多 context 原子性。

```csharp
await EfCoreTransactionExecutor.ExecuteInTransactionAsync(
    dbContext,
    async (db, ct) =>
    {
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
    },
    verifySucceeded: async (db, ct) =>
        await db.Orders.AnyAsync(o => o.Id == order.Id, ct),
    isolationLevel: IsolationLevel.ReadCommitted,
    cancellationToken: ct);
```

operation 委托必须 retry-safe。重试前 executor 会清空 context `ChangeTracker`（失败尝试后也会清空），因此委托每次调用都必须重新读取或重新应用全部变更。commit 前的 transient failure 可由 provider strategy 重试；需要时在 provider 上配置重试策略（例如 `EnableRetryOnFailure`）。commit 结果不确定时由 `verifySucceeded` 判断事务是否已确认提交。缺少该 probe 时 executor 抛 `EfCoreTransactionCommitVerificationException`，而不是盲目重试一个可能已经提交的事务。

同一 context 的嵌套 executor 调用会加入根逻辑事务，且不能选择不同隔离级别。跨另一个 DbContext 的嵌套调用 fail-closed。已存在的 `DbContext` 事务或 ambient `TransactionScope` 同样 fail-closed——应把 executor 调用作为事务根。

## 查询诊断

互补两件，均由 `AddPubSoftDbQueryDiagnostics()` 注册：

- `DbQueryDiagnostics` 是显式执行包装器——用 `ExecuteAsync`/`ExecuteNonQueryAsync` 包裹待测操作。校验采样/阈值/容量选项，跟踪的查询模板与延迟样本池各自有界（上限 100,000），计数器原子。日志与快照只含校验过的操作名与 SHA-256 SQL 指纹——原始 SQL、参数值、异常消息永不保留或记录；计算指纹用的 SQL 字节缓冲用后清零。
- `SlowQueryInterceptor` 是 `DbCommandInterceptor`，覆盖自动 EF 路径——context 执行的每条命令，包括无人包裹的 repository/`GetQueryable` 调用。在 AddDbContext lambda 内逐 context 挂载：

```csharp
services.AddDbContext<MyDbContext>((sp, o) =>
    o.UseMySql(cs, version).UsePubSoftQueryDiagnostics(sp));
```

达到/超过 `SlowQueryThreshold` 的命令以 warning 记录耗时与截断 SQL；`Enabled=false` 时跳过拦截器注册。未先注册诊断服务时 `UsePubSoftQueryDiagnostics` 抛错——静默空转只会复刻它要消除的半成品接线。

## 分页

`IQueryable<T>.ToPagedResultAsync(pageIndex, pageSize, maxPageSize = 200, ct)` 执行统一分页约定——`pageIndex` 下限 1、`pageSize` 收敛到 [1, `maxPageSize`]——返回 `PagedResultDto<T>`（`LongCountAsync` + `Skip`/`Take` + `ToListAsync`）。调用前必须先 `OrderBy`，无序 `Skip`/`Take` 结果不确定。需要不同上限的调用方传 `maxPageSize`；clamp 策略本身不可配。



## Identity 映射

`ConfigurePubSoftIdentityUserLogins()` 把外部登录绑定映射为 app-scoped 事实。关系模型中 `AppId` 必填，空字符串是显式 legacy/unknown 哨兵；逻辑唯一查找元组为 `(TenantId, LoginProvider, AppId, ProviderKey)`。非唯一 `(TenantId, LoginProvider, UnionId)` 索引支持跨应用相关查询。由于 `TenantId` 可空，可移植 SQL 并不保证多行 host-scope（`NULL`）在该唯一索引中冲突；依赖 null/host 作用域且需要唯一索引充当硬并发闸的宿主，必须补充 provider 专属的租户键归一化。迁移早期无 `AppId` 表时，宿主应以空字符串默认值加列，再显式回填/分类 legacy 行，并在 provider 专属迁移中重建唯一索引。不要为了逃避迁移把 appId/unionId 继续塞进 `ExtJson`——它们是查询键，不是不透明元数据。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `DatabaseMigrationServiceCollectionExtensions` `DbQueryDiagnosticsServiceCollectionExtensions` `EfCoreHealthCheckExtensions` `EfCoreServiceCollectionExtensions` `EfCoreServiceDefaultsExtensions`


## 数据库健康检查与 Snowflake 约定

`AddPubSoftEfCoreHealthCheck<TDbContext>(name = "db", probeSql = "SELECT 1")` 注册 `IAppHealthCheck`：开 scope、验 `CanConnectAsync`、执行探测语句——替代每个宿主复制的 `MySqlHealthCheck` 样板。

`builder.ApplySnowflakeIdConventions()`（`OnModelCreating` 中调用）把所有 `long` 主键标为 `ValueGenerated.Never`——替代配合 `SnowflakeIdGenerator` 的逐实体循环（ID 由客户端生成，存储不生成）。
