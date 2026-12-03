---
purpose: PubSoft.Messaging.Amqp 包级宿主接入指南
audience: 接入方宿主开发者
owner: PubSoft maintainers
last-reviewed: 2026-12-02
---

# PubSoft.Messaging.Amqp

PubSoft 事务性 outbox 的 AMQP 0-9-1（RabbitMQ）传输实现——
`AmqpOutboxDispatcher` 将 `OutboxMessage` 负载发布到声明为 durable 的
exchange，routing key 为 `{RoutingKeyPrefix}{EventType}`；broker 以
publisher confirm 确认接收后，outbox 行才标记为已投递；
`AmqpInboxSubscriber` 经 `IInboxMessageProcessor` 消费并以 `InboxReceipt` 去重。

## Broker 要求

已验证 RabbitMQ 4.x。dispatcher 依赖：

| 特性 | 用途 |
|---|---|
| Publisher confirms | at-least-once 投递——`DispatchAsync` 在 broker ack 前不返回 |
| `mandatory` 标志 + basic.return | 不可路由的 routing key 使投递失败，而不是静默丢消息 |
| AMQP headers | `x-outbox-id` / `x-outbox-aggkey` / `x-outbox-correlation-id`——消费端 `InboxReceipt` 去重键与链路关联 |

投递语义：publisher-confirm at-least-once。只有 receipt 与 handler 的事务状态
共同提交时，`InboxReceipt` 才能阻止已提交消息被重复处理；外部副作用仍需自身
幂等或 outbox。消息 header 值在客户端呈现为 `byte[]`（AMQP `longstr`）——按 UTF-8 解码。

## 配置

```csharp
services.AddPubSoftAmqpOutboxDispatcher(o =>
{
    o.BrokerUri = "amqp://user:pass@broker:5672/vhost";   // TLS 用 amqps://
    o.Exchange = "pubsoft.outbox";                        // 声明为 durable topic
    o.RoutingKeyPrefix = "outbox.";                       // key = 前缀 + EventType
});

services.AddHostedService(sp => new AmqpInboxSubscriber(
    new AmqpInboxOptions
    {
        BrokerUri = "amqp://user:pass@broker:5672/vhost",
        Queue = "order-svc.outbox.inbox",                 // durable；DeclareTopology 开启时自动声明
        Exchange = "pubsoft.outbox",
        BindingKey = "outbox.#",                          // 与发布侧 routing key 匹配
        ConsumerName = "order-svc",                       // InboxReceipt 去重标识——按逻辑消费者
        PrefetchCount = 16,
    },
    sp.GetRequiredService<IServiceScopeFactory>(),      // 逐消息 scope：inbox receipt 与
    (eventType, payloadJson, scoped, ct) =>             // handler 共享同一 scoped DbContext/租户
        HandleEventAsync(scoped, eventType, payloadJson, ct)));
```

IServiceScopeFactory 重载为每次投递创建 DI scope、在 scope 内解析
`IInboxMessageProcessor` 并把 scope 传给 handler——scoped（EF 后端）处理器保证每消息一个
scoped DbContext，单例订阅者不捕获任何上下文。IInboxMessageProcessor 重载仅适用于
singleton 安全的处理器；从根容器解析 scoped 处理器会在 ValidateScopes 下抛异常，或把
DbContext 钉在整个进程生命周期上。

订阅端手动 ack：`IInboxMessageProcessor` 返回（已处理或已登记 receipt）后才 ack。
handler 或 processor 失败会 reject + `requeue: true`，broker 会重新投递——毒消息
重投循环用死信 exchange 或 quorum 队列 `x-delivery-limit` 收敛（`QueueType`/
`DeliveryLimit`/`DeadLetterExchange` 选项）。用 reject 而非 nack，因为 RabbitMQ 4.3
起 `basic.nack` 重投不再计入 delivery-limit——reject 在所有版本都计数。缺少
`x-outbox-id` header 的投递会被 ack 后丢弃（非 outbox 流量）。
`DeclareTopology = false` 切换为外部托管拓扑——队列须已存在并完成绑定。
断线后按 `ReconnectDelay` 退避重连并重新订阅。 重连延迟带有有界对称抖动（`ReconnectJitterRatio`，默认 0.2 即 80%-120% 区间），broker 重启后副本群不会同步重连；比率设 0 可恢复固定节拍。
## 投递保障与边界

| 保障 | 机制 |
|---|---|
| broker 已接收消息 | publisher confirms；失败抛异常，outbox 重试 |
| 不可路由消息不静默丢弃 | `mandatory` return → `InvalidOperationException`；越过 confirm 窗口的 return 记日志 |
| 消费端去重 | `x-outbox-id` header——与 MQTT 传输同一契约（`PubSoft.Messaging.Outbox.OutboxHeaders`） |

宿主保留职责：vhost 与凭据保管、接入 `AmqpInboxSubscriber` 的事件 handler、
毒消息死信拓扑、broker 侧保留策略。发布端连接恢复委托给 RabbitMQ.Client automatic recovery（显式固定开启）：
连接断开期间 publish 快速失败，outbox 重试时复用同一 channel 实例——恢复完成后
该实例自愈，已记录的拓扑声明一并重建。唯一保留的手动重建是 channel 在连接
仍然健康时独立死亡（automatic recovery 永远不会恢复这种情形）；被替换或半成品
资源一律显式释放。outbox 行能否标记 delivered 由 publisher confirms 决定，
而不是由恢复机制决定。拓扑声明为 opt-out——订阅端默认自行声明
exchange/queue/binding，`DeclareTopology` 关闭时改由外部托管。Outbox 发布端的
`MaxPayloadBytes` 不限制入站消息；应配置 broker 消息大小上限，并在处理不可信
发布方的数据前校验事件负载大小。

## API surface

<!-- pubsoft:api-surface:start -->

机器维护的公开 API 面（重新生成：`dotnet run --project tools/PubSoft.DocsTool -- --sync`）。

<!-- pubsoft:api-surface:end -->
