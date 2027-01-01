---
purpose: EF Core persistence provider for PubSoft.Auditing - audit capture hook, durable storage, query, and retention on PubSoftDbContext
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Auditing.EntityFrameworkCore

EF Core persistence provider for `PubSoft.Auditing` — the pre-save change-capture hook, durable audit storage on `PubSoftDbContext`, the audit query service, and bounded retention cleanup. Audit contracts (`IAuditSnapshotSink`, `IAuditLogWriter`, snapshot types) live in `PubSoft.Auditing`; this package is their EF Core implementation.

> Doc pair required: this file (en) + `README.zh-CN.md` (zh-CN, same section order).

## Scope and Guarantees

What this package enforces: bounded capture (capacity overflow rejects the save), redaction-before-persistence, fail-closed startup validation of the audit model, bounded-batch retention. What it delegates: actor attribution mapping, retention scheduling, archival/export of purged rows — all host-owned.

## Setup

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

## Capture and Persistence

`AddPubSoftAuditChangeCapture()` registers a scoped, bounded `IAuditChangeCollector`, `IAuditScope`, and `AuditChangeCaptureHook`. The derived `PubSoftDbContext` must accept and pass its injected `ISaveChangesHook` to the base constructor; when a hook is registered but no constructor can receive it, the startup validator enrolled by `AddPubSoftEfCoreAuditPersistence` aborts the host with the required constructor shape — the misconfiguration previously produced zero entity-change rows with no error. Capture records entity type, key, change kind, timestamp, and changed property names. Values are off by default; when enabled, configured sensitive property names are replaced with `[REDACTED]`. Exceeding the collector capacity rejects the entire pending capture batch and prevents the database save. `IAuditScope` combines caller-supplied request metadata, business semantics, and the collector snapshot into an immutable in-memory result; it does not capture request bodies or exception messages. The snapshot records *change intent*, not committed state: it is built before `SaveChanges` runs and is not transaction-aware — a change whose transaction later rolls back can still appear in a `success: true` snapshot (the success flag means request outcome, not commit). Hosts needing commit-level audit must add a transaction-aware mechanism rather than trusting request status. The optional `PubSoft.AspNetCore` `UsePubSoftAudit()` middleware finalizes the scope and sends snapshots to an `IAuditSnapshotSink`.


`AddPubSoftAuditQuery<AppDbContext>()` registers the read side independently of the write pipeline — `AuditLogQueryService<TDbContext>` scoped, plus the same startup validator (deduplicated when both sides are registered), so query-only hosts do not pay for capture and a missing model mapping still aborts the host instead of serving empty pages. The service answers paged list queries (`GetListAsync`, filter object or parameter form) and single-row detail (`GetAsync`) under the same tenant fail-closed discipline: rows are scoped to the ambient tenant, a tenantless context yields empty results unless `includeAllTenants` is explicitly passed, and detail lookups cannot distinguish missing rows from cross-tenant ones. HTTP exposure is not included — `PubSoft.Auditing.AspNetCore` maps the query endpoints.
For durable EF storage, expose `DbSet<AuditLogRecord>` and `DbSet<AuditEntityChangeRecord>` on the derived context, call `modelBuilder.ConfigurePubSoftAuditPersistence()` after `base.OnModelCreating(modelBuilder)`, and register `AddPubSoftEfCoreAuditPersistence<AppDbContext>()`. The registration enrolls a startup validator that aborts the host when the audit entities are missing from the model — service registration alone never maps them. Audit records use Snowflake `long` ids assigned by the sink — a shared `IIdGenerator` is a hard prerequisite, but assembly is alias-aware: a host-registered concrete `SnowflakeIdGenerator` is reused automatically (never created, never guessed — worker ids must stay deliberate), an explicitly registered `IIdGenerator` always wins, and when nothing is registered resolution fails with guidance pointing at `services.AddPubSoftIdGenerator(workerId)` (or its configuration-bound overload) from `PubSoft.DependencyInjection`. The scoped sink writes the log and its change records through the host context. Both record types implement `IMultiTenant`; `PubSoftDbContext` assigns the active tenant and applies its dynamic tenant filter. The EF model must discover both DbSets before the base scope filters are built. Persisted value JSON only contains values already admitted by the collector's opt-in/redaction policy. Outbox forwarding is not included.

`AuditLogRecord.TraceId` (`varchar(64)`, standalone index) stores the W3C trace id so audit rows join directly with distributed traces and CDC event streams by `trace_id`. Existing `PubSoftAuditLogs` deployments need one host-owned migration adding the column and its index.

`AuditLogRecord.RequestBody`/`ResponseBody` (nullable `text`) store the opt-in body-capture excerpts. Because EF `INSERT` statements carry every mapped column whether or not capture is enabled, existing `PubSoftAuditLogs` deployments must apply one host-owned migration adding both columns before deploying the upgraded package — independent of capture intent. Against an unmigrated schema every audit insert fails while business requests continue; the only signal is the per-request `Audit finalization failed` warning. Adding nullable columns is backward compatible with the old binary, so migrate first, then deploy.

`AuditLogRecord.EntryPoint` (`varchar(32)`), `OperationName` (`varchar(256)`), and `CorrelationId` (`varchar(128)`, indexed) are first-class nullable operation metadata rather than overloaded HTTP fields. HTTP rows use `EntryPoint = "http"` and, once endpoint routing has run, the route pattern as `OperationName`; non-HTTP rows receive the explicit values supplied to `AuditOperationContext`. `AuditLogQueryFilter` and the ASP.NET query projection expose exact-match filters for all three. Because EF `INSERT` statements carry these columns even when they are null, existing `PubSoftAuditLogs` deployments need the host-owned additive migration (including the `(TenantId, EntryPoint, OperationName, StartedAt)` index) before deploying the upgraded sink.

Canonical MySQL-shaped additive migration:

```sql
ALTER TABLE `PubSoftAuditLogs` ADD `CorrelationId` varchar(128) NULL;
ALTER TABLE `PubSoftAuditLogs` ADD `EntryPoint` varchar(32) NULL;
ALTER TABLE `PubSoftAuditLogs` ADD `OperationName` varchar(256) NULL;

CREATE INDEX `IX_PubSoftAuditLogs_CorrelationId`
ON `PubSoftAuditLogs` (`CorrelationId`);

CREATE INDEX `IX_PubSoftAuditLogs_TenantId_EntryPoint_OperationName_StartedAt`
ON `PubSoftAuditLogs` (`TenantId`, `EntryPoint`, `OperationName`, `StartedAt`);
```

Apply it per database before routing any upgraded binary at that database. Old binaries tolerate the additive columns, so the safe rolling order is schema first, then upgraded hosts/workers.

Authenticated actor attribution is opt-in through `AuditMiddlewareOptions.CaptureActor` and a host-implemented `IAuditActorAccessor`; PubSoft does not infer claim names or administrator roles. Review that mapping and the identity retention policy per host. Do not place identity or administrator data in `Detail` as a workaround.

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

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `AuditPersistenceServiceCollectionExtensions`
- `PubSoft.Auditing.EntityFrameworkCore`: `AuditChangeCaptureHook` `AuditEntityChangeRecord` `AuditKeywordMatch` `AuditLogQueryFilter` `AuditLogQueryService<TDbContext>` `AuditLogRecord` `AuditPersistenceModelBuilderExtensions` `AuditRetentionCleanup<TDbContext>` `EfCoreAuditSnapshotSink<TDbContext>`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAuditChangeCapture` |
| `AddPubSoftAuditQuery` |
| `AddPubSoftEfCoreAuditPersistence` |
| `ConfigurePubSoftAuditPersistence` |

**(options & records)**

`Action`, `AuditLog`, `AuditLogId`, `Category`, `ChangedAt`, `ChangeKind`, `ClientIp`, `CorrelationId`, `Detail`, `DurationMilliseconds`, `EntityId`, `EntityType`, `EntryPoint`, `FailureCode`, `HttpMethod`, `IncludeAllTenants`, `IncludeTotalCount`, `IsAdministrator`, `Keyword`, `KeywordIncludeDetail`, `KeywordMatch`, `OperationName`, `PathPrefix`, `PropertiesJson`, `RequestBody`, `RequestPath`, `ResponseBody`, `StartedAfter`, `StartedAt`, `StartedBefore`, `StatusCode`, `SubjectId`, `SubjectName`, `Success`, `TargetId`, `TargetName`, `TargetType`, `TenantId`, `TraceId`, `UserAgent`

<!-- pubsoft:api-surface:end -->

