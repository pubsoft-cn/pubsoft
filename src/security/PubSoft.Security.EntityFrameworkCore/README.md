---
purpose: Optional EF Core persistence for PubSoft.Security refresh-rotation and revocation state
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-11-11
---

# PubSoft.Security.EntityFrameworkCore

Restart-durable `IRefreshTokenFamilyStore`, `ITokenDenylist`, and `ISubjectRevocationEpochStore` implementations backed by the host's own DbContext — for deployments that cannot lose rotation or revocation state across restarts and do not (yet) run Redis.

## Scope and Guarantees

- The refresh consume path is one atomic conditional `UPDATE` (single statement with `NOT EXISTS` on the revocation table), so concurrent consumes across instances resolve to exactly one winner — the same guarantee `RedisRefreshTokenFamilyStore` gives via Lua.
- Revoking a family writes a marker row; the consume update re-checks it in the same statement, so revocation wins the race.
- The denylist stores token ids (hashes), not raw tokens; `IsDeniedAsync` only matches unexpired entries.
- Revocation epochs are monotone compare-and-set at the row level: a backwards write is a no-op, and concurrent forward writes from racing replicas converge on the later epoch — the smaller epoch can never win and resurrect already-killed tokens.
- Fail-closed bounds: token ids/hashes, subjects, and reasons are length-checked before touching the database;
- Permission grants and role data scopes persist through the host's `PubSoftDbContext` — tenant assignment and scope filters come from the base context; `ReplaceRoleGrantsAsync` is a full replace of the role's grant set, not a merge. repeated denies for the same token id are an idempotent upsert, matching the memory and Redis stores; revocation retries never fail just because revocation already won.

## Setup

```csharp
// host DbContext
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.ConfigurePubSoftSecurityState();
}

// registration (host DbContext + IIdGenerator must already be registered)
services.AddDbContext<AppDbContext>(/* provider */);
services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(workerId));
services.AddPubSoftEfCoreRefreshTokenFamilyStore<AppDbContext>();
services.AddPubSoftEfCoreTokenDenylist<AppDbContext>();
services.AddPubSoftEfCoreSubjectRevocationEpochStore<AppDbContext>();
services.AddPubSoftRefreshTokenFamilyService();

// permission grants and role data scopes (opt-in, requires PubSoftDbContext)
services.AddPubSoftEfCorePermissionGrantProvider<AppDbContext>();
services.AddPubSoftEfCorePermissionGrantManager<AppDbContext>();
services.AddPubSoftEfCoreRoleDataScopeProvider<AppDbContext>();
```

```csharp
// permission/scope tables are opt-in model configuration
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftPermissionGrants();
    modelBuilder.ConfigurePubSoftRoleDataScopes();
}
```

## Options

No options types — bounds live on the contracts' own options (`RefreshTokenFamilyOptions`, `RedisTokenDenylistOptions`-style limits are enforced inside the stores). Entity column lengths: `TokenHash`/`FamilyId` 64, `TokenId` 128, `SubjectKey` 256, `Subject`/`Reason` 256. Timestamps persist as UTC ticks (`bigint`) so expiry comparisons translate on every provider, including providers without native temporal ordering such as SQLite.

## Residual Host Responsibilities

- Owns the schema: call `ConfigurePubSoftSecurityState` in `OnModelCreating` and ship the migration — the package creates nothing automatically.
- Permission/data-scope tables are opt-in: registration alone never maps them — `ConfigurePubSoftPermissionGrants`/`ConfigurePubSoftRoleDataScopes` in `OnModelCreating` plus a host-owned migration are required.
- Retention: expired rows are never auto-deleted (unlike Redis TTLs); schedule `PruneExpiredAsync` on both stores.
- The atomic consume relies on a single `UPDATE ... WHERE` statement at the provider's default isolation; it does not depend on explicit transactions, but host retry policies should treat it as idempotent-unsafe like any write.
- For multi-instance scale-out, `PubSoft.Security.Redis` remains the lower-latency shared store; EF is the restart-durable option, not the high-throughput one.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `SecurityEntityFrameworkCoreServiceCollectionExtensions`
- `PubSoft.Security.EntityFrameworkCore`: `EfCorePermissionGrantManager<TDbContext>` `EfCorePermissionGrantProvider<TDbContext>` `EfCoreRoleDataScopeProvider<TDbContext>` `PermissionGrantModelBuilderExtensions` `RoleDataScopeModelBuilderExtensions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftEfCorePermissionGrantManager` |
| `AddPubSoftEfCorePermissionGrantProvider` |
| `AddPubSoftEfCoreRefreshTokenFamilyStore` |
| `AddPubSoftEfCoreRoleDataScopeProvider` |
| `AddPubSoftEfCoreSubjectRevocationEpochStore` |
| `AddPubSoftEfCoreTokenDenylist` |
| `ConfigurePubSoftPermissionGrants` |
| `ConfigurePubSoftRoleDataScopes` |
| `ConfigurePubSoftSecurityState` |

**(options & records)**

`Consumed`, `DeniedAt`, `Epoch`, `ExpiresAt`, `FamilyExpiresAt`, `FamilyId`, `IssuedAt`, `Reason`, `Subject`, `SubjectKey`, `TokenExpiresAt`, `TokenHash`, `TokenId`

<!-- pubsoft:api-surface:end -->
