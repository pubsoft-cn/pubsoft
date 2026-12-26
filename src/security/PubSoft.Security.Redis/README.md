---
purpose: package-level hosting guide for PubSoft.Security.Redis
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Security.Redis

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/security/PubSoft.Security.Redis/README.zh-CN.md)


`PubSoft.Security.Redis` implements the `PubSoft.Security.INonceStore` contract for deployments that validate HMAC requests across multiple application instances. A nonce is reserved with one Redis `SET` using `NX` and a TTL; Redis Cluster routes each key independently. Concurrent attempts for the same scope and nonce produce at most one accepted reservation while the key exists.

The adapter hashes the length-delimited scope and nonce before constructing the Redis key, so raw app IDs/nonces are not stored in key names. Configure a deployment-specific `KeyPrefix` and Redis database. All instances that must share replay protection must use the same Redis deployment (any topology - standalone/Sentinel/Cluster are semantically equivalent), database, and prefix. A single-key Lua operation reads Redis server time and atomically sets the remaining TTL only if the absolute acceptance expiry is still in the future; synchronized clocks across application and Redis hosts remain an operational requirement.

## Registration

Register the adapter with the host-managed shared multiplexer:

```csharp
services.AddPubSoftRedisNonceStore(connection, options =>
{
    options.KeyPrefix = "production:edge-a:hmac-nonce:";
});
```

## Refresh Token Families

`AddPubSoftRedisRefreshTokenFamilyStore` registers the shared `IRefreshTokenFamilyStore` for multi-instance refresh-token rotation. Token records are hashes under `{KeyPrefix}{f:familyId}:tok:{sha256}`; the family revocation marker shares the `{f:familyId}` hash tag, so the consume script checks revocation and flips `used` in one atomic single-slot step — safe on Redis Cluster. A `tokptr:` lookup key resolves hash → familyId, and `sub:` sets index subject → familyIds.

A save spans cluster slots (`token record`, `tokptr`, `sub:`), so it cannot be one Redis Cluster transaction. Every step is idempotent; transient connection/timeout failures retry the whole save a bounded number of times (`SaveMaxAttempts`, exponential delay capped by `SaveRetryMaxDelay`) rather than assuming which step landed. Already-expired records are rejected before any write. Exhausted retries surface through the original exception and increment the `pubsoft.security.redis.refresh_token.save_retry_exhausted` metric.

The `sub:` set is an accelerative index, not the revocation source of truth. `RevokeSubjectAsync` reads it and then reconciles token records with a bounded `SCAN` under the configured prefix, revoking the union of both views; families recovered only by the scan increment `pubsoft.security.redis.refresh_token.subject_index_recovered_families`. The scan is paging and concurrency bounded by `RevocationScanPageSize`/`MaxRevocationScanKeys`; exceeding the budget, finding a non-replica scan endpoint disconnected, or deriving a cluster topology without full slot coverage fails revocation loudly instead of silently revoking an incomplete set. Redis `SCAN` still walks the logical database internally, so the budget bounds matched token-record processing rather than total keyspace scan cost; keep the store in an isolated database/prefix when that operational cost matters. Cluster scans prefer the discovered topology over duplicate configured DNS endpoints so each primary is scanned once when StackExchange.Redis can distinguish it, and the topology must cover the complete cluster slot space before scanning starts. `RevocationScanFallbackEnabled=false` reverts to index-only revocation and is an explicit performance/security trade-off, not a recommended default. One residual race remains outside Redis's single-key atomicity: a brand-new issuance that completes after the scan/marker write for the same subject can miss that revocation wave. Closing that hard guarantee requires a subject revocation epoch/versioned token validation contract; deployments that need strict logout-before-new-login semantics must enforce that ordering in the host.

The same durability caveat applies as for nonces: acknowledged writes lost to Redis failover can resurrect a consumed token or drop a revocation marker — tune persistence/replication to the threat model. Pair with `AddPubSoftRefreshTokenFamilyService` in `PubSoft.Security`.

## Token Denylist

`AddPubSoftRedisTokenDenylist` registers the shared `ITokenDenylist` — the revocation source of truth for multi-instance validators. Each deny entry is a hash key under `{KeyPrefix}{tokenId}` that expires at the denied token's own expiry, so the list self-cleans. The durability caveat applies again: a Redis failover that loses acknowledged writes can resurrect a revoked token until its TTL ends. Pair with `PubSoftJwtBearerOptions.CheckDenylist` in `PubSoft.Authentication.Jwt.AspNetCore` for the per-request check.

## Subject Revocation Epochs

`AddPubSoftRedisSubjectRevocationEpochStore` registers the shared `ISubjectRevocationEpochStore` — session revocation (password change, account disable, logout-everywhere) for multi-instance validators. Each marker lives under `{KeyPrefix}{subjectKey}` with the epoch as its value and expires at the configured deadline; writes are monotone compare-and-set so concurrent revocations converge on the later epoch. The keyspace is disjoint from the token denylist's — the two revocation semantics never collide even under the same prefix. Pair with `CheckRevocationEpoch` in `PubSoft.Authentication.Jwt.AspNetCore` and with refresh-family revocation on the write side.

## Operational Boundaries

Redis is part of the request authorization path. Connection errors propagate; the adapter does not fall back to `MemoryNonceStore`. Configure the multiplexer with the deployment's authentication, TLS, timeouts, and network policy. Cancellation stops waiting for the Redis operation but cannot roll back a command already sent; a canceled reservation may therefore consume that nonce until expiry, which is fail-closed for replay protection.

The Redis provider gives atomicity for one nonce key, not durable persistence across Redis data loss or failover configurations that can lose acknowledged writes. Select persistence/replication settings appropriate to the threat model and validate failover behavior operationally. The in-memory store remains suitable only for single-process use or tests.

The integration test uses two independent clients against a three-primary Redis Cluster and verifies one winner under concurrent reservation, scope separation, and expiry/reuse. This does not replace deployment-specific outage/failover validation.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `RedisNonceStoreServiceCollectionExtensions` `RedisRefreshTokenFamilyStoreServiceCollectionExtensions` `RedisSubjectRevocationEpochStoreServiceCollectionExtensions` `RedisTokenDenylistServiceCollectionExtensions`
- `PubSoft.Security.Redis`: `RedisNonceStore` `RedisNonceStoreOptions` `RedisRefreshTokenFamilyStore` `RedisRefreshTokenFamilyStoreOptions` `RedisSubjectRevocationEpochStore` `RedisSubjectRevocationEpochStoreOptions` `RedisTokenDenylist` `RedisTokenDenylistOptions`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftRedisNonceStore` |
| `AddPubSoftRedisRefreshTokenFamilyStore` |
| `AddPubSoftRedisSubjectRevocationEpochStore` |
| `AddPubSoftRedisTokenDenylist` |

**(options & records)**

`Database`, `KeyPrefix`, `MaxNonceLength`, `MaxRevocationScanKeys`, `MaxScopeLength`, `MaxSubjectKeyLength`, `MaxSubjectLength`, `MaxTokenIdLength`, `RevocationScanFallbackEnabled`, `RevocationScanPageSize`, `SaveMaxAttempts`, `SaveRetryInitialDelay`, `SaveRetryMaxDelay`

<!-- pubsoft:api-surface:end -->

