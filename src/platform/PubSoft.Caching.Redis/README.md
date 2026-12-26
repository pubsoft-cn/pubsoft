---
purpose: package-level hosting guide for PubSoft.Caching.Redis
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Caching.Redis

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Caching.Redis/README.zh-CN.md)

StackExchange.Redis-backed implementations of the `PubSoft.Caching` contracts. Requires a host-supplied `IConnectionMultiplexer`.

## Cache

```csharp
services.AddPubSoftRedisCache(multiplexer, options =>
{
    options.KeyPrefix = "myapp:";          // key namespace
    options.SerializerOptions = ctx;        // host source-gen STJ context
});
```

Or let configuration pick the provider — one call replaces a per-host
`if (redis) ... else ...` branch:

```csharp
services.AddPubSoftCache(configuration);   // reads the Caching section
// Caching:Provider = "memory" | "redis"  (missing or unknown values fail closed)
// Caching:Redis:ConnectionString         (required for redis; also Database/KeyPrefix/MaxValueBytes)
// Caching:Memory:MaxSize, Caching:Memory:CleanupIntervalSeconds
```

In the redis lane the multiplexer is DI-owned: connecting is deferred to first resolution and the container disposes it. Register your own `IConnectionMultiplexer` first to keep host ownership — the cache then reuses it.

`GetOrSetAsync` on a miss runs the factory then writes — concurrent callers and processes can all run it; duplicate work is prevented only by application idempotency or a distributed lock. The write-back is unconditional: removing the key while a factory is still in flight does **not** stop the completed factory from re-populating it, so `RemoveAsync` is not an invalidation barrier against in-flight factories here (the in-process cache in `PubSoft.Caching` provides both single-flight and the barrier — keyed invalidation that must win against slow factories belongs there or behind a distributed lock). `RemoveByPatternAsync` scans connected primary endpoints in batches — prefer explicit key lists for routine invalidation. Batch APIs are not transactional.

`MaxValueBytes` is enforced on the UTF-8 JSON representation by both `SetAsync` and `SetManyAsync`; oversized values fail before Redis writes are issued.

## Distributed lock

```csharp
services.AddPubSoftRedisDistributedLock(multiplexer, options => options.KeyPrefix = "myapp:locks:");
```

`AddPubSoftRedisCheck()` adds a `redis` health check (PING + latency) via `IHealthChecksBuilder` — the Redis counterpart of the EF health check, for `/health` endpoints.

```csharp
await using var lease = await distributedLock.AcquireAsync("order:42", TimeSpan.FromSeconds(30));
if (lease is null) return;                          // contended
var fencing = ((IFencedLockHandle)lease).FencingToken; // pass to the protected resource
```

- Acquire + fencing `INCR` in a single Lua step; hash tags keep both keys in one Cluster slot
- Lease expiry must be between 1 millisecond and 7 days; lock options are snapshotted when the lock is constructed
- Release is owner-token compare-and-delete — a stale holder cannot delete a re-acquired lock
- `ExtendAsync` is explicit; **no automatic renewal**. Pick a lease that covers the operation
- The lease is a duration bound, not a correctness guarantee — downstream resources must validate the monotonically increasing fencing token
- The fencing counter persists by default (`FenceRetention = Timeout.InfiniteTimeSpan`) so tokens never regress; setting a finite retention bounds counter memory for high-cardinality lock keyspaces at the cost of possible reset after idle gaps

For single-process coordination use the in-process lock in `PubSoft.Caching` instead — see [its README](../../platform/PubSoft.Caching/README.md).

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftCache` |
| `AddPubSoftRedisCache` |
| `AddPubSoftRedisCheck` |
| `AddPubSoftRedisDistributedLock` |

**(options & records)**

`Database`, `FenceRetention`, `KeyPrefix`, `MaxValueBytes`, `SerializerOptions`

<!-- pubsoft:api-surface:end -->
