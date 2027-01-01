---
purpose: PubSoft.Auditing 的 EF Core 持久化提供器——PubSoftDbContext 上的审计捕获钩子、持久化存储、查询与保留清理
audience: 集成方宿主开发者
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Auditing.EntityFrameworkCore

`PubSoft.Auditing` 的 EF Core 持久化提供器——保存前变更捕获钩子、基于 `PubSoftDbContext` 的持久化审计存储、审计查询服务与有界保留清理。审计契约（`IAuditSnapshotSink`、`IAuditLogWriter`、快照类型）在 `PubSoft.Auditing`；本包是它们的 EF Core 实现。

## 范围与保障

本包强制：有界捕获（容量溢出拒绝保存）、落库前脱敏、审计模型的 fail-closed 启动校验、有界批次的保留清理。委托宿主：操作者归因映射、保留调度、清除行的归档导出——均为宿主自留责任。

## 安装与注册

```csharp
services.AddPubSoftEfCoreAuditPersistence<AppDbContext>();
services.AddPubSoftAuditChangeCapture();
```

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftAuditPersistence();
}
```

## 捕获与持久化

`AddPubSoftAuditChangeCapture()` 注册 scoped 有界 `IAuditChangeCollector`、`IAuditScope` 与 `AuditChangeCaptureHook`；派生 `PubSoftDbContext` 须把注入的 `ISaveChangesHook` 传给基类构造；当钩子已注册但构造函数无法接收时，`AddPubSoftEfCoreAuditPersistence` 登记的启动验证器会带构造范式中止宿主——该错配此前表现为实体变更零行且无任何报错。捕获记录实体类型、键、变更种类、时间戳与变更字段名。值默认不采集；启用后配置的敏感字段名替换为 `[REDACTED]`。collector 容量满时整批拒绝并阻止数据库保存。`IAuditScope` 将调用方提供的请求元数据、业务语义与 collector 快照合并为不可变内存结果——不捕获请求体或异常消息。快照记录的是*变更意图*而非已提交状态：它在 `SaveChanges` 执行前构建且不感知事务——事务回滚的变更仍可能出现在 `success: true` 快照里（success 语义是请求结果而非提交）。需要提交级审计的宿主须自行引入事务感知机制，不能只信请求状态。可选 `PubSoft.AspNetCore` `UsePubSoftAudit()` 中间件 finalize scope 并把快照发给 `IAuditSnapshotSink`。


`AddPubSoftAuditQuery<AppDbContext>()` 独立于写入管线注册读侧——scoped `AuditLogQueryService<TDbContext>`，并登记同一启动验证器（双侧同注册时去重）：纯查询宿主无需承担捕获管线成本，模型缺映射照样中止宿主而非静默服务空页。服务在同一租户 fail-closed 纪律下应答分页列表（`GetListAsync`，过滤器对象或参数两种形态）与单行 detail（`GetAsync`）：行按环境租户隔离，无租户上下文返回空集除非显式传 `includeAllTenants`；detail 查询无法区分缺失行与跨租户行。HTTP 暴露不含在内——由 `PubSoft.Auditing.AspNetCore` 映射查询端点。
持久化审计存储：派生 context 暴露 `DbSet<AuditLogRecord>`/`DbSet<AuditEntityChangeRecord>`，`base.OnModelCreating` 后调 `modelBuilder.ConfigurePubSoftAuditPersistence()`，并注册 `AddPubSoftEfCoreAuditPersistence<AppDbContext>()`；该注册同时登记启动验证器，模型缺审计实体即中止宿主——仅注册服务从不映射实体。审计记录使用 sink 端赋值的 Snowflake `long` id——共享 `IIdGenerator` 是硬前置，但装配是别名感知的：宿主已注册的具体 `SnowflakeIdGenerator` 被自动复用（永不创建、永不猜测——worker id 必须刻意），显式注册的 `IIdGenerator` 恒优先，全无注册时解析失败并给出指向 `PubSoft.DependencyInjection` 的 `services.AddPubSoftIdGenerator(workerId)`（或其配置绑定重载）的指引。scoped sink 经宿主 context 写日志与变更记录。两种记录都实现 `IMultiTenant`；`PubSoftDbContext` 自动赋当前租户并应用动态租户过滤器。EF model 须在基类 scope 过滤器构建前发现两个 DbSet。持久化的值 JSON 只含 collector opt-in/脱敏策略已许可的值。审计 Outbox 转发由可选 `PubSoft.Auditing.Outbox` 提供。

`AuditLogRecord.TraceId`（`varchar(64)`，独立索引）存 W3C trace id——审计行可直接按 `trace_id` 与分布式 trace、CDC 事件流 join。存量 `PubSoftAuditLogs` 部署需要宿主补一条加列加索引的迁移。

`AuditLogRecord.RequestBody`/`ResponseBody`（可空 `text`）存放 opt-in 的 body 捕获摘录。EF 的 `INSERT` 语句无论捕获是否启用都会携带全部已映射列，因此存量 `PubSoftAuditLogs` 部署必须在部署升级包之前先执行一次宿主侧迁移补上这两列——与是否打算启用捕获无关。面对未迁移的 schema，每条审计 INSERT 都会失败而业务请求照常继续；唯一信号是每次请求一条 `Audit finalization failed` 警告。新增可空列对旧二进制向后兼容，正确顺序是先迁移、后部署。

`AuditLogRecord.EntryPoint`（`varchar(32)`）、`OperationName`（`varchar(256)`）与 `CorrelationId`（`varchar(128)`，带索引）是一等可空操作元数据，不再过载进 HTTP 字段。HTTP 行使用 `EntryPoint = "http"`，endpoint routing 完成后以路由模板作为 `OperationName`；非 HTTP 行使用 `AuditOperationContext` 显式提供的值。`AuditLogQueryFilter` 与 ASP.NET 查询投影对三者暴露精确匹配过滤。EF 的 `INSERT` 即使在这些列为 null 时也会携带它们，因此存量 `PubSoftAuditLogs` 部署必须先执行宿主侧 additive 迁移（含 `(TenantId, EntryPoint, OperationName, StartedAt)` 索引），再部署升级后的 sink。

canonical MySQL 形态 additive migration：

```sql
ALTER TABLE `PubSoftAuditLogs` ADD `CorrelationId` varchar(128) NULL;
ALTER TABLE `PubSoftAuditLogs` ADD `EntryPoint` varchar(32) NULL;
ALTER TABLE `PubSoftAuditLogs` ADD `OperationName` varchar(256) NULL;

CREATE INDEX `IX_PubSoftAuditLogs_CorrelationId`
ON `PubSoftAuditLogs` (`CorrelationId`);

CREATE INDEX `IX_PubSoftAuditLogs_TenantId_EntryPoint_OperationName_StartedAt`
ON `PubSoftAuditLogs` (`TenantId`, `EntryPoint`, `OperationName`, `StartedAt`);
```

按每个数据库先把迁移执行完，再把升级后的二进制指向该库。旧二进制兼容这些 additive 列，因此滚动部署的安全顺序是先 schema、后升级 host/worker。

Actor 归因经 `AuditMiddlewareOptions.CaptureActor` + 宿主实现的 `IAuditActorAccessor` opt-in——PubSoft 不推断 claim 名或管理员角色；按宿主审查该映射与身份保留策略，不要把身份/管理员数据塞进 `Detail`。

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

（由 PublicAPI 台账再生）
