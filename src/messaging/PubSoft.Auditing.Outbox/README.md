---
purpose: package-level hosting guide for PubSoft.Auditing.Outbox
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Auditing.Outbox

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/messaging/PubSoft.Auditing.Outbox/README.zh-CN.md)

Routes finalized `AuditRequestSnapshot`s through the durable Outbox instead of writing audit tables directly:

```csharp
services.AddPubSoftOutbox<AppDbContext>();
services.AddPubSoftAuditOutbox<AppDbContext>();
```

`AddPubSoftAuditOutbox` selects the audit sink; it does not register the outbox publisher, `AppDbContext`, or `IIdGenerator`. Register `AddPubSoftOutbox<AppDbContext>()` and those dependencies separately. The host also owns dispatcher/worker and consumer registration.

> **Forwarding only — not final audit persistence.** This package contains no built-in consumer or persister for `pubsoft.auditing.snapshot.v1`. Registering the sink means pipeline-composition checks can see an `IAuditSnapshotSink`, but registration alone never writes `PubSoftAuditLogs`: snapshots merely accumulate as outbox rows until a host-owned, idempotent consumer decodes and persists them. If the intent is direct managed audit-table persistence, use `AddPubSoftEfCoreAuditPersistence<AppDbContext>()` from `PubSoft.Auditing.EntityFrameworkCore` instead; otherwise treat the consumer as required host assembly, not an optional optimization. The package deliberately stops at forwarding because transport subscription, inbox dedup, optional custom outbox serialization, and final audit persistence are separate composition decisions.

## Semantics

- The versioned snapshot payload is staged into an isolated `DbContext` instance built from the same options; `WriteAsync` saves only the outbox row. Pending business changes tracked by the request's shared context are never committed by an audit write — including on the failure path, where committing them would corrupt the unit of work. Audit-outbox rows are independent records and do not share the business transaction.
- Delivery to the audit store is at-least-once; the host must run an `IOutboxDispatcher` + idempotent consumer that persists snapshots.
- The isolated context is constructed per write and resolves ambient constructor dependencies (tenant/member scope contexts) from the current scope, so tenant scoping still applies. The publisher is constructed over that isolated context; DI-registered id generator, options, event serializer, and time provider still flow through. A host-replaced `IOutboxPublisher` implementation does not apply to audit snapshots.
- Snapshot events are published with the stable outbox contract key `pubsoft.auditing.snapshot.v1` (`OutboxAuditSnapshotSink<TDbContext>.SnapshotEventType`), not the CLR type name. Consumers keyed to the older CLR-name compatibility shape must be migrated or the outbox drained before deploying this version.

## Boundaries

The host owns dispatcher registration, payload privacy/retention review, consumer implementation, and consumer idempotency. The direct EF audit sink (`PubSoft.Auditing.EntityFrameworkCore`) remains available independently — choose one per pipeline.

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAuditOutbox` |

**(options & records)**

`SchemaVersion`, `Snapshot`

<!-- pubsoft:api-surface:end -->
