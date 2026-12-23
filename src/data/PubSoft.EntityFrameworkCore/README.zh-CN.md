---
purpose: PubSoft.EntityFrameworkCore 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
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

`AddPubSoftAuditChangeCapture()` 注册 scoped 有界 `IAuditChangeCollector`、`IAuditScope` 与 `AuditChangeCaptureHook`；派生 `PubSoftDbContext` 须把注入的 `ISaveChangesHook` 传给基类构造；当钩子已注册但构造函数无法接收时，`AddPubSoftEfCoreAuditPersistence` 登记的启动验证器会带构造范式中止宿主——该错配此前表现为实体变更零行且无任何报错。捕获记录实体类型、键、变更种类、时间戳与变更字段名。值默认不采集；启用后配置的敏感字段名替换为 `[REDACTED]`。collector 容量满时整批拒绝并阻止数据库保存。`IAuditScope` 将调用方提供的请求元数据、业务语义与 collector 快照合并为不可变内存结果——不捕获请求体或异常消息。快照记录的是*变更意图*而非已提交状态：它在 `SaveChanges` 执行前构建且不感知事务——事务回滚的变更仍可能出现在 `success: true` 快照里（success 语义是请求结果而非提交）。需要提交级审计的宿主须自行引入事务感知机制，不能只信请求状态。可选 `PubSoft.AspNetCore` `UsePubSoftAudit()` 中间件 finalize scope 并把快照发给 `IAuditSnapshotSink`。

持久化审计存储：派生 context 暴露 `DbSet<AuditLogRecord>`/`DbSet<AuditEntityChangeRecord>`，`base.OnModelCreating` 后调 `modelBuilder.ConfigurePubSoftAuditPersistence()`，并注册 `AddPubSoftEfCoreAuditPersistence<AppDbContext>()`；该注册同时登记启动验证器，模型缺审计实体即中止宿主——仅注册服务从不映射实体。审计记录使用 sink 端赋值的 Snowflake `long` id——注册共享 `IIdGenerator`（`PubSoft.DependencyInjection` 的 `services.AddPubSoftIdGenerator(workerId)`）是硬前置，sink 构造期解析，缺失即 DI 失败。scoped sink 经宿主 context 写日志与变更记录。两种记录都实现 `IMultiTenant`；`PubSoftDbContext` 自动赋当前租户并应用动态租户过滤器。EF model 须在基类 scope 过滤器构建前发现两个 DbSet。持久化的值 JSON 只含 collector opt-in/脱敏策略已许可的值。审计 Outbox 转发由可选 `PubSoft.Auditing.Outbox` 提供。

`AuditLogRecord.TraceId`（`varchar(64)`，独立索引）存 W3C trace id——审计行可直接按 `trace_id` 与分布式 trace、CDC 事件流 join。存量 `PubSoftAuditLogs` 部署需要宿主补一条加列加索引的迁移。

`AuditLogRecord.RequestBody`/`ResponseBody`（可空 `text`）存放 opt-in 的 body 捕获摘录。EF 的 `INSERT` 语句无论捕获是否启用都会携带全部已映射列，因此存量 `PubSoftAuditLogs` 部署必须在部署升级包之前先执行一次宿主侧迁移补上这两列——与是否打算启用捕获无关。面对未迁移的 schema，每条审计 INSERT 都会失败而业务请求照常继续；唯一信号是每次请求一条 `Audit finalization failed` 警告。新增可空列对旧二进制向后兼容，正确顺序是先迁移、后部署。

Actor 归因经 `AuditMiddlewareOptions.CaptureActor` + 宿主实现的 `IAuditActorAccessor` opt-in——PubSoft 不推断 claim 名或管理员角色；按宿主审查该映射与身份保留策略，不要把身份/管理员数据塞进 `Detail`。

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

## 审计保留与归档

`AuditRetentionCleanup<TDbContext>` 对已持久化的 `AuditLogRecord`（及其 `AuditEntityChangeRecord` 子行）做显式分批清理。由宿主直接调用——无自动调度。

```csharp
var cleanup = new AuditRetentionCleanup<AppDbContext>(dbContext, timeProvider);

// 删除超过窗口的审计行（全租户）
await cleanup.DeleteStartedBeforeAsync(TimeSpan.FromDays(90), batchSize: 500, ct);

// 或限定单租户（null = 仅 Host 域行）
await cleanup.DeleteStartedBeforeAsync(TimeSpan.FromDays(90), tenantId: 7);
```

`ArchiveStartedBeforeAsync` 增加 export-before-delete：每批**连同 EntityChanges** 加载，交给宿主 `exportAsync` 回调，导出成功才删除——导出失败该批保留。回调往**同一** DbContext 写历史行时归档+删除在一次 `SaveChanges` 原子提交；其他目的地（文件/对象存储）为 at-least-once。返回值只计删除的 audit-log 行数。

库刻意不带调度器——节奏是宿主策略决策。生产接线是原语之上的薄宿主服务（集群安全形态用 `PubSoft.Scheduling` 作业）：

```csharp
// 每晚执行；节奏与窗口按宿主保留策略调整。
services.AddHostedService<AuditRetentionWorker>();

public sealed class AuditRetentionWorker(IServiceProvider services, ILogger<AuditRetentionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var deleted = await new AuditRetentionCleanup<AppDbContext>(db)
                    .DeleteStartedBeforeAsync(TimeSpan.FromDays(30), cancellationToken: stoppingToken);
                if (deleted > 0) logger.LogInformation("audit retention swept {Count} rows", deleted);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("audit retention sweep failed ({Type})", exception.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
        }
    }
}
```

写入量要入容量规划：写密集端点每请求 +1 审计行 +N 变更行。保留节奏应在行到来**之前**就位，不是等表大了再补。

## 手动审计写入

`AddPubSoftEfCoreAuditPersistence<T>` 同时注册 `IAuditLogWriter`（`PubSoft.Auditing`）用于 HTTP 请求 scope 外的业务语义审计：

```csharp
await auditWriter.WriteAsync(new AuditLogEntry(
    new AuditBusinessContext("Auth", "PasswordReset", "User", targetId: "42", detail: "via admin"),
    Actor: new AuditActorContext("7", "admin", IsAdministrator: true),
    Success: true,
    Metrics: new Dictionary<string, string> { ["retries"] = "0" }));
```

手动项与中间件捕获项走同一 `IAuditSnapshotSink` 管线——同表、同保留期、同归档。`Metrics` 按键序并入 `Detail`（16 KiB 上限）。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `AuditPersistenceServiceCollectionExtensions` `DatabaseMigrationServiceCollectionExtensions` `DbQueryDiagnosticsServiceCollectionExtensions` `EfCoreHealthCheckExtensions` `EfCoreServiceCollectionExtensions` `EfCoreServiceDefaultsExtensions`
- `PubSoft.EntityFrameworkCore`: `AuditChangeCaptureHook` `DbContextOptionsBuilderDiagnosticsExtensions` `DbQueryDiagnostics` `DbQueryDiagnosticsOptions` `DiagnosticSnapshot` `EfCoreHealthCheck<TDbContext>` `EfCorePagingExtensions` `EfCorePermissionGrantManager<TDbContext>` `EfCorePermissionGrantProvider<TDbContext>` `EfCoreQueryExtensions` `EfCoreRoleDataScopeProvider<TDbContext>` `EfCoreTransactionCommitVerificationException` `EfCoreTransactionExecutor` `EncryptionMigrationReport` `EncryptionModelBuilderExtensions` `IPubSoftUnitOfWork<TDbContext>` `ISaveChangesHook` `IdentityModelBuilderExtensions` `LegacyIdMapModelBuilderExtensions` `PermissionGrantModelBuilderExtensions` `PubSoftDbContext` `PubSoftEncryptionMigrator` `PubSoftUnitOfWork<TDbContext>` `QuerySnapshot` `RoleDataScopeModelBuilderExtensions` `SlowQueryInterceptor` `SnowflakeModelBuilderExtensions` `TenantModelBuilderExtensions`
- `PubSoft.EntityFrameworkCore.Auditing`: `AuditEntityChangeRecord` `AuditKeywordMatch` `AuditLogQueryFilter` `AuditLogQueryService<TDbContext>` `AuditLogRecord` `AuditPersistenceModelBuilderExtensions` `AuditRetentionCleanup<TDbContext>` `EfCoreAuditSnapshotSink<TDbContext>`
- `PubSoft.EntityFrameworkCore.Migrations`: `DatabaseMigrationService` `EfCoreDatabaseSchemaMigrator<TDbContext>` `IDataSeeder` `IDatabaseMigrationService` `IDatabaseSchemaMigrator`

## 数据库健康检查与 Snowflake 约定

`AddPubSoftEfCoreHealthCheck<TDbContext>(name = "db", probeSql = "SELECT 1")` 注册 `IAppHealthCheck`：开 scope、验 `CanConnectAsync`、执行探测语句——替代每个宿主复制的 `MySqlHealthCheck` 样板。

`builder.ApplySnowflakeIdConventions()`（`OnModelCreating` 中调用）把所有 `long` 主键标为 `ValueGenerated.Never`——替代配合 `SnowflakeIdGenerator` 的逐实体循环（ID 由客户端生成，存储不生成）。
