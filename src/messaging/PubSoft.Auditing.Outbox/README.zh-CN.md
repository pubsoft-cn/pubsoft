---
purpose: PubSoft.Auditing.Outbox 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Auditing.Outbox

[English](README.md) | **简体中文**

将 finalized `AuditRequestSnapshot` 经持久化 Outbox 转发，而非直接写审计表：

```csharp
services.AddPubSoftOutbox<AppDbContext>();
services.AddPubSoftAuditOutbox<AppDbContext>();
```

`AddPubSoftAuditOutbox` 只选择审计 sink，不会注册 Outbox publisher、`AppDbContext` 或 `IIdGenerator`。需另行注册 `AddPubSoftOutbox<AppDbContext>()` 及这些依赖；dispatcher/worker 与消费者也由宿主注册。

## 语义

- 版本化 snapshot payload 写入按相同 options 构建的隔离 `DbContext` 实例；`WriteAsync` 只保存 outbox 行。请求共享 context 中待保存的业务变更永远不会随审计写入一起提交——包括失败路径（在那里提交它们会破坏工作单元语义）。审计 outbox 行是独立记录，不与业务事务共享。
- 到审计存储的投递为 at-least-once；宿主须运行 `IOutboxDispatcher` + 幂等消费者持久化 snapshot
- 隔离 context 按写入构造，其环境构造依赖（租户/成员范围上下文）从当前 scope 解析，因此租户作用域仍然生效。publisher 基于该隔离 context 构造；DI 中注册的 id 生成器、options、事件序列化器与 time provider 仍然流入。宿主替换的 `IOutboxPublisher` 实现不作用于审计 snapshot。
- snapshot 事件使用稳定 outbox 契约键 `pubsoft.auditing.snapshot.v1`（`OutboxAuditSnapshotSink<TDbContext>.SnapshotEventType`），而不是 CLR 类型名。仍按旧 CLR-name 兼容形态匹配的消费者必须先迁移，或先排空 outbox 后再部署该版本。

## 边界

dispatcher 注册、payload 隐私/保留期审查、消费者幂等归宿主。直连 EF 审计 sink（`PubSoft.EntityFrameworkCore`）可独立使用——每条管线二选一。
