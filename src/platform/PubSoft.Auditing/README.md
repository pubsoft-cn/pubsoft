---
purpose: package-level hosting guide for PubSoft.Auditing
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Auditing

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Auditing/README.zh-CN.md)

Framework-independent audit primitives — no ASP.NET Core or EF Core dependency. Covers two write paths that converge on a single sink pipeline:

## Choosing the write path

Use `IAuditLogWriter` when the operation only needs business-semantic evidence ("password reset happened", "operator changed a setting"). Use `IAuditScope` when business semantics must be joined with EF entity-change capture in one immutable operation snapshot.

`IAuditScope` is an entrypoint-owned mutable unit of work, not an entry-neutral ambient service. Exactly one entrypoint owner initializes it, runs the operation, finalizes it, and writes the snapshot before the surrounding DI scope is disposed. The HTTP middleware is only the built-in HTTP owner; message consumers, jobs, CLI commands, and test hosts need their own owner or `AuditOperationExecutor`. Mutating an uninitialized or finalized scope fails fast because silent loss would hide integration defects. A scope explicitly configured with `Enabled = false` is different: after the same lifecycle validation, capture methods become inert no-ops and `Finalize` returns null.


## Request-scope auditing

`AuditScope` tracks one operation's audit context: business semantics via `SetBusiness` (category/action/target/detail), failure marking (`MarkFailure`), and a bounded `AuditChangeCollector` — default captures change field names only, values require explicit opt-in and sensitive fields are masked. `Finalize` produces an `AuditRequestSnapshot` handed to the host's `IAuditSnapshotSink`. `AuditRequestContext.TraceId` carries the caller-supplied W3C trace id through to the sink — middleware fills it from the ambient `Activity`.

## Manual business auditing

`IAuditLogWriter.WriteAsync(AuditLogEntry)` writes business-semantic entries outside any request scope — logins, password resets, admin actions:

```csharp
await writer.WriteAsync(new AuditLogEntry(
    new AuditBusinessContext("demo-app", "updated", "item", "itemId", detail: "manual entry"),
    new AuditActorContext("subject-7", "demo-user"),
    Success: true,
    Metrics: new Dictionary<string, string> { ["retries"] = "0" }));
```

`Metrics` render deterministically into `Detail` (16 KiB bound). Manual and request-scope entries share the same sink, table, retention, and archival behavior. Entries stamp `AuditLogEntry.TraceId` when set, otherwise the ambient `Activity` trace id — message consumers can pass the upstream trace id explicitly to keep end-to-end correlation.

## Non-HTTP operation auditing

`AuditOperationExecutor` is the standard owner for one message/job/CLI unit of work. Register it in the same scoped audit pipeline and execute the business body inside it:

```csharp
services.AddPubSoftAuditOperationExecutor();

await executor.ExecuteAsync(
    new AuditOperationContext(
        AuditEntryPoints.Message,
        operationName: "orders.order-placed.v1",
        actor: new AuditActorContext("integration", "orders-consumer"),
        correlationId: message.CorrelationId),
    async cancellationToken =>
    {
        await HandleMessageAsync(cancellationToken);
    },
    cancellationToken);
```

The caller still owns the surrounding per-message/per-job DI scope; the executor resolves the scoped `IAuditScope`, initializes before the body, marks operation failure on exceptions, finalizes exactly once, and writes a non-null snapshot before returning. Transport acknowledgement therefore belongs after `ExecuteAsync` completes. `OperationCanceledException` is recorded with failure code `OperationCanceled`, while the original cancellation still escapes so shutdown/retry semantics remain transport-owned. Other business exceptions likewise remain dominant; audit failure never reclassifies them. Snapshot-write failure is best-effort by default and only fails an otherwise successful operation when `SinkFailureMode = FailOperation` is explicitly chosen. Because executor use is an explicit per-operation opt-in, the operation itself counts as evidence by default: even an empty successful handler writes a row carrying entrypoint, operation, actor, and correlation metadata. Set `AlwaysEmitOperationAudit = false` only for high-volume operations that deliberately want HTTP-style evidence-free-success suppression; disabled scopes never emit rows either way.

Inbox dedup placement is part of the contract because the executor has no dedup awareness of its own. Wrapping the whole `ProcessOnceAsync` call treats admission plus processing as the operation; wrapping only the handler callback means already-receipted duplicates never reach the executor. With the default always-emit posture, that placement also decides whether a duplicate delivery leaves an operation row. Redelivery after a rollback can produce another row in either placement because the audit write is deliberately outside the business transaction. Strict sink failure does not create exactly-once audit retry: if the business transaction already committed, the redelivery is receipted as a duplicate; depending on placement it may leave an operation-only row, but it does not rerun the business handler or recreate business/entity evidence. The body must complete the database unit-of-work it owns before returning. In particular, the built-in inbox processor saves handler changes after the handler callback returns: when business changes exist only in that final `SaveChanges`, nesting the executor inside the callback finalizes too early. Wrap or decorate the processor call at the consumer entrypoint, or make the handler complete its own explicit save boundary before returning.

`TraceId` is validated as a W3C trace id. `CorrelationId` is the separate opaque propagation token because outbox correlation values are not required to be W3C-shaped; put those values there instead of weakening the trace field. Tenant attribution comes from the ambient tenant context already established in the surrounding DI scope; the executor neither infers nor trusts producer-claimed tenant metadata. The executor deliberately does not activate or flush a SaveChanges boundary and does not make audit commit-aware: snapshots remain change-intent evidence under the same honesty boundary as HTTP auditing.


## Actor attribution

`IAuditActorAccessor` is opt-in — the host maps claims to actor identity; nothing is inferred by default. `PubSoft.AspNetCore` ships `AddCurrentSubjectAuditActor()`, which bridges `ICurrentSubjectAccessor` into `AuditActorContext` so hosts that already resolve a subject need no mapping code.

## Sensitive fields

Entity property values are redacted when either `SensitiveProperties` name-matches
or the property is marked `[AuditSensitive]` — the attribute is the declarative
path, the option the bulk/overrides path; either one triggers `[REDACTED]` in
captured old/new values. Redaction needs `CaptureValues = true`.

## Boundaries

The collector rejects the whole batch when full rather than silently truncating. Durable persistence (`EfCoreAuditSnapshotSink`, `AuditRetentionCleanup`, `ArchiveStartedBeforeAsync`) lives in `PubSoft.Auditing.EntityFrameworkCore`; Outbox forwarding lives in `PubSoft.Auditing.Outbox`; HTTP capture middleware lives in `PubSoft.AspNetCore` (`UsePubSoftAudit`).

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAuditOperationExecutor` |

**(options & records)**

`Action`, `Actor`, `AlwaysEmitOperationAudit`, `AuditGetRequests`, `Business`, `CaptureValues`, `Category`, `ChangedAt`, `Changes`, `ClientIp`, `CorrelationId`, `Detail`, `DisplayName`, `Duration`, `Enabled`, `EntityId`, `EntityType`, `EntryPoint`, `FailureCode`, `HttpMethod`, `IgnoredEntityTypes`, `IsAdministrator`, `MaxChangedPropertiesPerEntity`, `MaxChanges`, `MaxStringValueLength`, `Metrics`, `NewValue`, `OldValue`, `OperationName`, `Properties`, `Request`, `RequestBody`, `RequestPath`, `ResponseBody`, `SensitiveProperties`, `SinkFailureMode`, `StartedAt`, `StatusCode`, `SubjectId`, `Success`, `TargetId`, `TargetName`, `TargetType`, `TraceId`, `UserAgent`

<!-- pubsoft:api-surface:end -->
