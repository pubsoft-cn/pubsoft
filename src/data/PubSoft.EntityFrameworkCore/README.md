---
purpose: package-level hosting guide for PubSoft.EntityFrameworkCore
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.EntityFrameworkCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/data/PubSoft.EntityFrameworkCore/README.zh-CN.md)


`PubSoft.EntityFrameworkCore` adds an optional EF Core 10 adapter over the scope and soft-delete contracts in `PubSoft.Domain`. It has no ABP dependency. The current slice contains `PubSoftDbContext`, scope-safe repositories, scoped unit-of-work registration, `IgnoreScopeFilters()`, bounded manual query diagnostics, and the optional `PubSoft.Auditing` pre-save capture hook. Audit persistence and provider-specific integrations remain separate work.
`PubSoft.EntityFrameworkCore` adds an optional EF Core 10 adapter over the scope and soft-delete contracts in `PubSoft.Domain`. It has no ABP dependency. The current slice contains `PubSoftDbContext`, scope-safe repositories, scoped unit-of-work registration, `IgnoreScopeFilters()`, and bounded manual query diagnostics; auditing and provider-specific integrations remain separate work.

## Scope Filters

`PubSoftDbContext` registers named filters for `IMultiTenant`, `IMemberScoped`, and `ISoftDelete` entities. Filter expressions read context instance properties so a cached EF model does not capture the scope from the first context that created it.

- Tenant filtering matches `TenantId` to `ITenantContext.TenantId`; a null current tenant sees only rows whose tenant ID is null.
- Member filtering is fail-closed: when `IMemberScopeContext.IsMemberScoped` is true but the current member ID is null, queries match an empty result set instead of silently widening. When `IsMemberScoped` is false, rows are not restricted by member.
- `IgnoreScopeFilters()` disables only tenant and member filtering. The soft-delete filter remains active.
- `IgnoreQueryFilters()` disables every named filter and can expose deleted rows; reserve it for explicit audit or recovery paths.

For cross-tenant lookups that should still hide deleted rows, use `query.IgnoreScopeFilters()`; do not replace it with EF's parameterless `IgnoreQueryFilters()`.

The host supplies the current tenant/member context implementations when constructing its `DbContext`. A typical derived context passes those contracts to the base constructor and exposes its `DbSet` properties:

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

Register the repository and unit of work as scoped services so they share the host's scoped `DbContext`:

```csharp
services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
services.AddPubSoftRepository<Order, long, AppDbContext>();
services.AddPubSoftUnitOfWork<AppDbContext>();
```

`IRepository<TEntity, TKey>` contracts live in `PubSoft.Domain`; `IEfCoreRepository` additionally exposes `DbSet<TEntity>`. `FindAsync` uses a filtered primary-key query and checks tracked instances against the current scope, so a row previously loaded through an explicit filter bypass is not returned by an ordinary lookup. Key lookup currently supports single-column primary keys only. Repository update/delete operations reject entity instances outside the active non-null tenant/member scope.

## Save Behavior

For added `IMultiTenant` entities, a missing `TenantId` is assigned from the current tenant context. An explicitly set tenant ID is preserved. Removing an `ISoftDelete` entity changes it to `IsDeleted = true` and records `DeletionTime` in UTC; non-soft-delete entities retain EF's normal delete behavior. Re-removing an already soft-deleted row throws: the conversion would otherwise repeat as a no-op UPDATE while the caller's count reports false success — physical purge must bypass the pipeline explicitly with `IgnoreQueryFilters().Where(/* IsDeleted and restated ownership predicates */).ExecuteDeleteAsync()`. Both synchronous and asynchronous `SaveChanges` paths apply these rules.

An optional `ISaveChangesHook` runs after tenant assignment and before soft-delete conversion on both save paths. It can inspect or stage the original tracked change intent; if it throws, `SaveChanges` is not called. The hook is synchronous and must not perform I/O. `AddPubSoftSaveChangesHook<TDbContext, THook>()` registers it scoped.

`AddPubSoftAuditChangeCapture()` registers a scoped, bounded `IAuditChangeCollector`, `IAuditScope`, and `AuditChangeCaptureHook`. The derived `PubSoftDbContext` must accept and pass its injected `ISaveChangesHook` to the base constructor; when a hook is registered but no constructor can receive it, the startup validator enrolled by `AddPubSoftEfCoreAuditPersistence` aborts the host with the required constructor shape — the misconfiguration previously produced zero entity-change rows with no error. Capture records entity type, key, change kind, timestamp, and changed property names. Values are off by default; when enabled, configured sensitive property names are replaced with `[REDACTED]`. Exceeding the collector capacity rejects the entire pending capture batch and prevents the database save. `IAuditScope` combines caller-supplied request metadata, business semantics, and the collector snapshot into an immutable in-memory result; it does not capture request bodies or exception messages. The snapshot records *change intent*, not committed state: it is built before `SaveChanges` runs and is not transaction-aware — a change whose transaction later rolls back can still appear in a `success: true` snapshot (the success flag means request outcome, not commit). Hosts needing commit-level audit must add a transaction-aware mechanism rather than trusting request status. The optional `PubSoft.AspNetCore` `UsePubSoftAudit()` middleware finalizes the scope and sends snapshots to an `IAuditSnapshotSink`.

For durable EF storage, expose `DbSet<AuditLogRecord>` and `DbSet<AuditEntityChangeRecord>` on the derived context, call `modelBuilder.ConfigurePubSoftAuditPersistence()` after `base.OnModelCreating(modelBuilder)`, and register `AddPubSoftEfCoreAuditPersistence<AppDbContext>()`. The registration enrolls a startup validator that aborts the host when the audit entities are missing from the model — service registration alone never maps them. Audit records use Snowflake `long` ids assigned by the sink — registering a shared `IIdGenerator` (`services.AddPubSoftIdGenerator(workerId)` from `PubSoft.DependencyInjection`) is a hard prerequisite; the sink resolves it eagerly and DI fails closed when it is missing. The scoped sink writes the log and its change records through the host context. Both record types implement `IMultiTenant`; `PubSoftDbContext` assigns the active tenant and applies its dynamic tenant filter. The EF model must discover both DbSets before the base scope filters are built. Persisted value JSON only contains values already admitted by the collector's opt-in/redaction policy. Outbox forwarding is not included.

`AuditLogRecord.TraceId` (`varchar(64)`, standalone index) stores the W3C trace id so audit rows join directly with distributed traces and CDC event streams by `trace_id`. Existing `PubSoftAuditLogs` deployments need one host-owned migration adding the column and its index.

`AuditLogRecord.RequestBody`/`ResponseBody` (nullable `text`) store the opt-in body-capture excerpts. Because EF `INSERT` statements carry every mapped column whether or not capture is enabled, existing `PubSoftAuditLogs` deployments must apply one host-owned migration adding both columns before deploying the upgraded package — independent of capture intent. Against an unmigrated schema every audit insert fails while business requests continue; the only signal is the per-request `Audit finalization failed` warning. Adding nullable columns is backward compatible with the old binary, so migrate first, then deploy.

Authenticated actor attribution is opt-in through `AuditMiddlewareOptions.CaptureActor` and a host-implemented `IAuditActorAccessor`; PubSoft does not infer claim names or administrator roles. Review that mapping and the identity retention policy per host. Do not place identity or administrator data in `Detail` as a workaround.

The SQLite relational tests exercise context changes against one cached EF model, automatic tenant assignment, selective scope bypass, scope-safe repository lookup/write behavior, scoped registrations, unit-of-work saving, and soft-delete interception. This package does not provide a distributed tenant/member context, database provider, or cross-tenant authorization policy.

## Retryable Transactions

`EfCoreTransactionExecutor` wraps one scoped `DbContext` operation in an explicit EF `IDbContextTransaction` and executes it through the provider's EF execution strategy. It is deliberately narrow: one DbContext, one database transaction, no ambient `TransactionScope`, and no distributed/multi-context atomicity claim.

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

The operation delegate must be retry-safe. Before retry attempts the executor clears the context `ChangeTracker` (and also clears it after failed attempts), so the delegate must re-read or re-apply every change on each invocation. Transient failures before commit can be retried by the provider strategy; configure the provider retrying strategy (for example `EnableRetryOnFailure`) where appropriate. If commit outcome is ambiguous, `verifySucceeded` decides whether the transaction is known to have committed. Without that probe the executor throws `EfCoreTransactionCommitVerificationException` instead of blindly retrying a possibly committed transaction.

Nested executor calls on the same context join the root logical transaction and cannot choose a different isolation level. Nested calls on another DbContext fail closed. A pre-existing `DbContext` transaction or ambient `TransactionScope` also fails closed; make the executor call the transaction root instead.

## Query Diagnostics

Two complementary pieces, both registered by `AddPubSoftDbQueryDiagnostics()`:

- `DbQueryDiagnostics` is an explicit execution wrapper - call `ExecuteAsync` or `ExecuteNonQueryAsync` around the operation to measure. It validates sampling/threshold/capacity options, bounds tracked query templates and latency reservoirs (each capacity is capped at 100,000), and uses atomic counters for concurrent operations. Logs and snapshots contain only a validated operation name and a SHA-256 SQL fingerprint; raw SQL, parameter values, and exception messages are never retained or logged. The SQL byte buffer used to compute the fingerprint is cleared after hashing.
- `SlowQueryInterceptor` is a `DbCommandInterceptor` covering the automatic EF path - every command a context executes, including repository/`GetQueryable` calls nothing wraps. Attach it per context inside the AddDbContext lambda:

```csharp
services.AddDbContext<MyDbContext>((sp, o) =>
    o.UseMySql(cs, version).UsePubSoftQueryDiagnostics(sp));
```

Commands at or above `SlowQueryThreshold` log a warning with elapsed time and truncated SQL; `Enabled=false` skips the interceptor registration. `UsePubSoftQueryDiagnostics` throws when the diagnostics services were not registered - a silent no-op would hide the same half-wiring it prevents.

## Paging

`IQueryable<T>.ToPagedResultAsync(pageIndex, pageSize, maxPageSize = 200, ct)` runs the shared paging convention - `pageIndex` floors at 1, `pageSize` clamps to [1, `maxPageSize`] - and returns `PagedResultDto<T>` (`LongCountAsync` + `Skip`/`Take` + `ToListAsync`). Apply `OrderBy` before calling; unordered `Skip`/`Take` is not deterministic. Callers needing a different ceiling pass `maxPageSize`; the clamp policy itself is not configurable.

## Audit Retention and Archival

`AuditRetentionCleanup<TDbContext>` performs explicit, bounded-batch cleanup of persisted `AuditLogRecord` rows (and their `AuditEntityChangeRecord` children). It is invoked directly by the host — nothing schedules or triggers it automatically.

```csharp
var cleanup = new AuditRetentionCleanup<AppDbContext>(dbContext, timeProvider);

// Delete audit rows older than the window (all tenants)
await cleanup.DeleteStartedBeforeAsync(TimeSpan.FromDays(90), batchSize: 500, ct);

// Or restrict deletion to one tenant (null = host-scope rows only)
await cleanup.DeleteStartedBeforeAsync(TimeSpan.FromDays(90), tenantId: 7);
```

`ArchiveStartedBeforeAsync` adds export-before-delete: each batch is loaded **with** its entity changes, handed to a host `exportAsync` callback, and deleted only after export succeeds — a failed export leaves the batch in place. When the callback writes history rows to the *same* DbContext, archive and delete commit atomically in one `SaveChanges`; for other destinations (file/object store) the semantics are at-least-once. The return value counts deleted audit-log rows only.

The library deliberately ships no scheduler — cadence is a host policy decision. The production wiring is a thin hosted service over the primitive (or a `PubSoft.Scheduling` job for the cluster-safe form):

```csharp
// Runs nightly; adjust cadence and window per host retention policy.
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

Write volume matters: mutation-dense endpoints add one audit row plus N entity-change rows per request — capacity planning should carry that multiplier, and the retention cadence should be in place **before** the rows arrive, not after the table is already large.

## Manual Audit Writes

`AddPubSoftEfCoreAuditPersistence<T>` also registers `IAuditLogWriter` (`PubSoft.Auditing`) for business-semantic audit entries outside an HTTP request scope:

```csharp
await auditWriter.WriteAsync(new AuditLogEntry(
    new AuditBusinessContext("Auth", "PasswordReset", "User", targetId: "42", detail: "via admin"),
    Actor: new AuditActorContext("7", "admin", IsAdministrator: true),
    Success: true,
    Metrics: new Dictionary<string, string> { ["retries"] = "0" }));
```

Manual entries flow through the same `IAuditSnapshotSink` pipeline as middleware-captured entries, so they share the same table, retention, and archival behavior. `Metrics` are rendered deterministically into `Detail` (bounded to 16 KiB).

## Public API surface

_Generated from `PublicAPI.Unshipped.txt` (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `AuditPersistenceServiceCollectionExtensions` `DatabaseMigrationServiceCollectionExtensions` `DbQueryDiagnosticsServiceCollectionExtensions` `EfCoreHealthCheckExtensions` `EfCoreServiceCollectionExtensions` `EfCoreServiceDefaultsExtensions`
- `PubSoft.EntityFrameworkCore`: `AuditChangeCaptureHook` `DbContextOptionsBuilderDiagnosticsExtensions` `DbQueryDiagnostics` `DbQueryDiagnosticsOptions` `DiagnosticSnapshot` `EfCoreHealthCheck<TDbContext>` `EfCorePagingExtensions` `EfCorePermissionGrantManager<TDbContext>` `EfCorePermissionGrantProvider<TDbContext>` `EfCoreQueryExtensions` `EfCoreRoleDataScopeProvider<TDbContext>` `EfCoreTransactionCommitVerificationException` `EfCoreTransactionExecutor` `EncryptionMigrationReport` `EncryptionModelBuilderExtensions` `IPubSoftUnitOfWork<TDbContext>` `ISaveChangesHook` `IdentityModelBuilderExtensions` `LegacyIdMapModelBuilderExtensions` `PermissionGrantModelBuilderExtensions` `PubSoftDbContext` `PubSoftEncryptionMigrator` `PubSoftUnitOfWork<TDbContext>` `QuerySnapshot` `RoleDataScopeModelBuilderExtensions` `SlowQueryInterceptor` `SnowflakeModelBuilderExtensions` `TenantModelBuilderExtensions`
- `PubSoft.EntityFrameworkCore.Auditing`: `AuditEntityChangeRecord` `AuditKeywordMatch` `AuditLogQueryFilter` `AuditLogQueryService<TDbContext>` `AuditLogRecord` `AuditPersistenceModelBuilderExtensions` `AuditRetentionCleanup<TDbContext>` `EfCoreAuditSnapshotSink<TDbContext>`
- `PubSoft.EntityFrameworkCore.Migrations`: `DatabaseMigrationService` `EfCoreDatabaseSchemaMigrator<TDbContext>` `IDataSeeder` `IDatabaseMigrationService` `IDatabaseSchemaMigrator`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAuditChangeCapture` |
| `AddPubSoftDatabaseMigrationService` |
| `AddPubSoftDbQueryDiagnostics` |
| `AddPubSoftEfCoreAuditPersistence` |
| `AddPubSoftEfCoreHealthCheck` |
| `AddPubSoftEfCoreMigration` |
| `AddPubSoftEfCorePermissionGrantManager` |
| `AddPubSoftEfCorePermissionGrantProvider` |
| `AddPubSoftEfCoreRoleDataScopeProvider` |
| `AddPubSoftEfCoreServiceDefaults` |
| `AddPubSoftRepository` |
| `AddPubSoftRequestUnitOfWork` |
| `AddPubSoftSaveChangesHook` |
| `AddPubSoftSaveParticipant` |
| `AddPubSoftUnitOfWork` |
| `ConfigurePubSoftAuditPersistence` |
| `ConfigurePubSoftIdentityUserLogins` |
| `ConfigurePubSoftIdentityUsers` |
| `ConfigurePubSoftLegacyIdMaps` |
| `ConfigurePubSoftPermissionGrants` |
| `ConfigurePubSoftRoleDataScopes` |
| `ConfigurePubSoftTenants` |
| `HasPubSoftEncryption` |
| `UsePubSoftQueryDiagnostics` |

**(options & records)**

`Action`, `AuditLog`, `AuditLogId`, `AverageMs`, `Category`, `ChangedAt`, `ChangeKind`, `ClientIp`, `Conflicts`, `Count`, `Detail`, `DurationMilliseconds`, `Enabled`, `EntityId`, `EntityType`, `ErrorCount`, `FailureCode`, `HelpLink`, `HResult`, `HttpMethod`, `IncludeAllTenants`, `IncludeTotalCount`, `IsAdministrator`, `Keyword`, `KeywordMatch`, `MaxLatencySamplesPerTemplate`, `MaxMs`, `MaxQueryTemplates`, `Operation`, `P50Ms`, `P95Ms`, `P99Ms`, `PathPrefix`, `PropertiesJson`, `QueryFingerprint`, `RequestBody`, `RequestPath`, `ResponseBody`, `Rewritten`, `SampleRate`, `SkippedAmbiguous`, `SlowQueryCount`, `SlowQueryThreshold`, `Source`, `StartedAfter`, `StartedAt`, `StartedBefore`, `StatusCode`, `SubjectId`, `SubjectName`, `Success`, `TargetId`, `TargetName`, `TargetType`, `TenantId`, `TopQueries`, `TotalErrors`, `TotalMs`, `TotalQueries`, `TraceId`, `UnsupportedEncryptedColumns`, `UserAgent`

<!-- pubsoft:api-surface:end -->

## Database health and Snowflake conventions

`AddPubSoftEfCoreHealthCheck<TDbContext>(name = "db", probeSql = "SELECT 1")` registers an `IAppHealthCheck` that opens a scope, verifies `CanConnectAsync`, and runs the probe statement — drop-in for the usual per-host `MySqlHealthCheck` boilerplate.

`builder.ApplySnowflakeIdConventions()` in `OnModelCreating` marks every `long` primary key `ValueGenerated.Never` — replaces the copy-pasted entity loop that pairs with `SnowflakeIdGenerator` (client assigns ids, the store never generates).

