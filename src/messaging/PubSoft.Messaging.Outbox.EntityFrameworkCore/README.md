---
purpose: EF Core persistence provider for the PubSoft outbox/inbox abstractions
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---
# PubSoft.Messaging.Outbox.EntityFrameworkCore

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/messaging/PubSoft.Messaging.Outbox.EntityFrameworkCore/README.zh-CN.md)

EF Core persistence provider for `PubSoft.Messaging.Outbox`: store, publisher, inbox receipt processor, and bounded retention cleanup over the host's `PubSoftDbContext`. The abstractions, dispatch machinery, worker, and delivery semantics are documented in the [`PubSoft.Messaging.Outbox` readme](../PubSoft.Messaging.Outbox/README.md); this package is the integration-band implementation that binds them to EF Core.

## Scope and Guarantees

- Outbox rows stage in the same database (and, when the host chooses, the same transaction) as business state — the publish-write atomicity boundary is the host's `SaveChanges` call, documented in the abstraction package.
- Everything here is EF Core-bound by design. Custom non-EF stores implement the abstraction package's interfaces directly and never take this dependency.

## Setup

The host's `PubSoftDbContext` must configure the outbox model alongside its business entities:

```csharp
using PubSoft.Messaging.Outbox.EntityFrameworkCore;

protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftOutbox();
    modelBuilder.Entity<Order>().HasKey(order => order.Id);
}
```

Register the provider, then explicitly opt into the worker:

```csharp
// Required: outbox rows use Snowflake `long` ids assigned client-side —
// register one shared generator per replica (workerId must be unique 0-31).
services.AddPubSoftIdGenerator(workerId);

services.AddPubSoftOutbox<AppDbContext>(options =>
{
    options.BatchSize = 50;
    options.MaxAttempts = 5;
});
services.AddScoped<IOutboxDispatcher, BillingDispatcher>();
services.AddPubSoftOutboxWorker();
```

`AddPubSoftOutbox<TDbContext>` registers `IOutboxPublisher`, `IOutboxStore`, `IInboxMessageProcessor`, `IOutboxDeadLetterOperations`, `EfCoreInboxConsumerStatusQuery<TDbContext>`, and the dispatch processor over `TDbContext`. The id-generator dependency is alias-aware: a host-registered concrete `SnowflakeIdGenerator` is reused automatically (never created, never guessed), an explicit `IIdGenerator` registration always wins, and a missing registration fails with assembly guidance rather than a bare resolution error. The worker and the dispatcher stay opt-in — see the abstraction package readme for worker semantics, tenant scopes, and serializer configuration.

## Operator Queries, Watermarks, and Controlled Requeue

`IOutboxDeadLetterOperations` is metadata-first. List pages never include payloads; payload inspection is a separate operation because payloads can carry business-sensitive data. All operations are scoped to the ambient tenant partition by default (the host partition when `TenantId` is null). Cross-tenant operator visibility requires the explicit `includeAllTenants` argument; missing and cross-tenant rows are intentionally indistinguishable without it.

```csharp
var page = await deadLetterOperations.QueryDeadLettersAsync(new OutboxDeadLetterQuery
{
    EventType = "orders.order-placed.v1",
    Take = 50
}, cancellationToken);

var counts = await deadLetterOperations.GetCountsAsync(cancellationToken: cancellationToken);

// Privileged operator path - expose only behind host authorization.
var payload = await deadLetterOperations.GetPayloadAsync(messageId, cancellationToken: cancellationToken);

var result = await deadLetterOperations.RequeueAsync(
    messageId,
    reason: "operator reviewed poison payload after consumer fix",
    cancellationToken: cancellationToken);
```

Requeue is controlled, not replay automation: one explicit id, only from `DeadLetter`, one atomic conditional transition to `Pending`, and a mandatory bounded operator reason. The row records `RequeueCount`, `LastRequeuedAt`, and `LastRequeueReason`; `AttemptCount` resets for the new delivery campaign while `LastErrorCode` is retained as evidence of the failed campaign. The next worker poll can claim the row normally. The reason is durable metadata returned by list pages, so keep it operational and never paste payload, secrets, or personal data into it. Hosts still own operator authorization and any business-audit hook around the action.

`EfCoreInboxConsumerStatusQuery<TDbContext>` reads durable successful-processing watermarks from committed inbox receipts:

```csharp
var watermarks = await inboxStatusQuery.GetWatermarksAsync(
    "orders-consumer",
    cancellationToken: cancellationToken);
```

The result is grouped by tenant partition and is empty when the consumer has no visible receipts — the query does not invent a synthetic zero watermark. `ProcessedCount` and `LastProcessedAtUtc` are operational progress primitives, not a domain-specific freshness SLO. The watermark is retention-bound because it is derived from surviving receipts: `InboxRetentionCleanup` can make an inactive consumer regress to empty. Do not interpret it as a monotone high-watermark table.

Schema migration is host-owned and mandatory for existing outbox tables: `PubSoftOutboxMessages` gains `RequeueCount` (non-nullable integer, existing rows zero), nullable `LastRequeuedAt`, and nullable `LastRequeueReason` (`varchar(256)`). `LastRequeuedAt` is a `bigint` containing UTC ticks, matching the provider's existing timestamp representation. EF inserts carry the mapped columns even when null, so migrate before deploying the upgraded provider.

Canonical MySQL-shaped additive migration:

```sql
ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeueReason` varchar(256) NULL;
ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeuedAt` bigint NULL;
ALTER TABLE `PubSoftOutboxMessages` ADD `RequeueCount` int NOT NULL DEFAULT 0;
```

Apply it per database before routing any upgraded worker/host at that database. Old binaries tolerate the additive columns, so the safe rolling order is schema first, then upgraded workers/hosts.

## Options

See `OutboxOptions` in the abstraction package — this provider consumes the same options object unchanged.

## Residual Host Responsibilities

- Database migration for the outbox/inbox tables remains the host's — the model configuration only maps them.
- Operator authorization, payload-access policy, business audit, and replay approval around dead-letter operations remain host-owned; the package supplies primitives but never auto-replays.
- Retention deletion is never scheduled implicitly; `InboxRetentionCleanup<TDbContext>` is the explicit bounded primitive the host invokes on its own cadence.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `OutboxEntityFrameworkCoreServiceCollectionExtensions`
- `PubSoft.Messaging.Outbox.EntityFrameworkCore`: `EfCoreInboxConsumerStatusQuery<TDbContext>` `EfCoreInboxMessageProcessor<TDbContext>` `EfCoreOutboxDeadLetterOperations<TDbContext>` `EfCoreOutboxPublisher<TDbContext>` `EfCoreOutboxStore<TDbContext>` `InboxRetentionCleanup<TDbContext>` `OutboxModelBuilderExtensions`
<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftOutbox` |
| `ConfigurePubSoftOutbox` |

<!-- pubsoft:api-surface:end -->
