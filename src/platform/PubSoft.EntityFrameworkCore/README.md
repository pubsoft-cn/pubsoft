---
purpose: package-level hosting guide for PubSoft.EntityFrameworkCore
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.EntityFrameworkCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.EntityFrameworkCore/README.zh-CN.md)


`PubSoft.EntityFrameworkCore` adds an optional EF Core 10 adapter over the scope and soft-delete contracts in `PubSoft.Domain`. It has no ABP dependency. The current slice contains `PubSoftDbContext`, scope-safe repositories, scoped unit-of-work registration, `IgnoreScopeFilters()`, bounded manual query diagnostics, Audit capture and persistence live in the separate `PubSoft.Auditing.EntityFrameworkCore` provider package.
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

The SQLite relational tests exercise context changes against one cached EF model, automatic tenant assignment, selective scope bypass, scope-safe repository lookup/write behavior, scoped registrations, unit-of-work saving, and soft-delete interception. This package does not provide a distributed tenant/member context, database provider, or cross-tenant authorization policy.


Audit change capture, persistence, query, and retention moved to the `PubSoft.Auditing.EntityFrameworkCore` provider package — see its README. The `ISaveChangesHook` primitive above is the integration point it plugs into.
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



## Identity mappings

`ConfigurePubSoftIdentityUserLogins()` maps external-login bindings as app-scoped facts. `AppId` is required in the relational model and the empty string is the explicit legacy/unknown sentinel; the logical unique lookup tuple is `(TenantId, LoginProvider, AppId, ProviderKey)`. A non-unique `(TenantId, LoginProvider, UnionId)` index supports cross-application correlation lookups. Because `TenantId` is nullable, portable SQL does not guarantee that multiple host-scope (`NULL`) rows conflict in that unique index; hosts relying on null/host scope must add provider-specific tenant-key normalization when the index must be a hard race guard. Hosts migrating pre-`AppId` tables should add the column with an empty-string default, backfill or deliberately classify legacy rows, then recreate the unique index in a provider-specific migration. Do not move appId/unionId into `ExtJson` to avoid that migration - they are query keys, not opaque metadata.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `DatabaseMigrationServiceCollectionExtensions` `DbQueryDiagnosticsServiceCollectionExtensions` `EfCoreHealthCheckExtensions` `EfCoreServiceCollectionExtensions` `EfCoreServiceDefaultsExtensions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftDatabaseMigrationService` |
| `AddPubSoftDbQueryDiagnostics` |
| `AddPubSoftEfCoreHealthCheck` |
| `AddPubSoftEfCoreMigration` |
| `AddPubSoftEfCoreServiceDefaults` |
| `AddPubSoftRepository` |
| `AddPubSoftRequestUnitOfWork` |
| `AddPubSoftSaveChangesHook` |
| `AddPubSoftSaveParticipant` |
| `AddPubSoftUnitOfWork` |
| `ConfigurePubSoftIdentityUserLogins` |
| `ConfigurePubSoftIdentityUsers` |
| `ConfigurePubSoftLegacyIdMaps` |
| `ConfigurePubSoftTenants` |
| `HasPubSoftEncryption` |
| `UsePubSoftQueryDiagnostics` |

**(options & records)**

`AverageMs`, `Conflicts`, `Count`, `Enabled`, `ErrorCount`, `HelpLink`, `HResult`, `MaxLatencySamplesPerTemplate`, `MaxMs`, `MaxQueryTemplates`, `Operation`, `P50Ms`, `P95Ms`, `P99Ms`, `QueryFingerprint`, `Rewritten`, `SampleRate`, `SkippedAmbiguous`, `SlowQueryCount`, `SlowQueryThreshold`, `Source`, `TopQueries`, `TotalErrors`, `TotalMs`, `TotalQueries`, `UnsupportedEncryptedColumns`

<!-- pubsoft:api-surface:end -->

## Database health and Snowflake conventions

`AddPubSoftEfCoreHealthCheck<TDbContext>(name = "db", probeSql = "SELECT 1")` registers an `IAppHealthCheck` that opens a scope, verifies `CanConnectAsync`, and runs the probe statement — drop-in for the usual per-host `MySqlHealthCheck` boilerplate.

`builder.ApplySnowflakeIdConventions()` in `OnModelCreating` marks every `long` primary key `ValueGenerated.Never` — replaces the copy-pasted entity loop that pairs with `SnowflakeIdGenerator` (client assigns ids, the store never generates).

