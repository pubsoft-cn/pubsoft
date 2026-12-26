---
purpose: EF Core persistence for the client capability matrix - host-migrated grant table with write-path cache invalidation.
audience: integrating host developers, reviewers
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities.EntityFrameworkCore

EF Core persistence for the client capability matrix: host-migrated grant table, write-time validation, and write-path cache invalidation so security-tightening mutations are never delayed by the evaluator cache TTL.

> Doc pair required: this file (en) + `README.zh-CN.md` (zh-CN, same section order).

## Scope and Guarantees

- **Host-owned schema**: the store creates nothing by itself. Map the table in the host DbContext and own the migration — the same contract as every PubSoft EF state provider.
- **Write-time validation**: `UpsertAsync` validates the grant shape before persisting, so malformed data never enters through the first-class path.
- **Lenient reads, fail-closed**: rows edited outside the first-class path (hand-edited SQL, legacy data) parse leniently — malformed JSON degrades to empty lists, and empty action lists deny everything at evaluation. The read side never crashes enforcement and never throws a gate open.
- **Write-path invalidation**: upsert and delete remove the affected client's cache entry in the same operation (when an `ICache` is registered), so a disable or delete takes effect within seconds rather than after the cache lifetime. Invalidation failure is not fatal — the stale entry lapses within the TTL, which exists exactly for this window.
- **Whole-row replacement**: `UpsertAsync` replaces the grant atomically keyed by client code; partial updates are read-modify-write at the caller, keeping the concurrency story explicit.

## Setup

```csharp
// host DbContext:
protected override void OnModelCreating(ModelBuilder modelBuilder)
    => modelBuilder.ConfigurePubSoftClientCapabilityState();
// then add the PubSoftClientCapabilityGrants table through a host-owned migration

services.AddDbContext<MyDbContext>(...);
services.AddPubSoftMemoryCache();      // or Redis - participates in write-path invalidation
services.AddPubSoftEfCoreClientCapabilityStore<MyDbContext>();
services.AddPubSoftClientCapabilities();
```

Requires a registered `PubSoft.Core.IIdGenerator` (snowflake) for new row ids.

## Options

The store consumes `ClientCapabilityOptions.CacheKeyPrefix` for invalidation — keep it consistent with the evaluator's options (configure once, both consume).

## Residual Host Responsibilities

- **Migrations are host-owned** — the table shape is mapped, never auto-created.
- **Management surface** — CRUD endpoints/UI over the store are the host's (or control plane's) surface; this package provides the write path they should funnel through so validation and invalidation cannot be bypassed.
- **Multi-tenancy** — the table keys on client code alone; tenant-scoped matrices are a future evolution if adoption proves the need.

## Public API surface

Generated from the package public API surface — regenerate via the DocsTool sync.

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftEfCoreClientCapabilityStore` |
| `ConfigurePubSoftClientCapabilityState` |

**(options & records)**

`ActionsJson`, `ClientCode`, `CreatedAt`, `DimensionsJson`, `IsEnabled`, `Remark`, `UpdatedAt`

<!-- pubsoft:api-surface:end -->

