---
purpose: PubSoft.Messaging.Mqtt 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.Messaging.Mqtt

PubSoft 事务性 outbox 的 MQTT 传输——`MqttOutboxDispatcher` 将 `OutboxMessage`
载荷发布到 `{TopicPrefix}{EventType}`；`MqttInboxSubscriber` 经
`IInboxMessageProcessor` 消费并以 `InboxReceipt` 去重。

## Broker 要求

**需要 MQTT 5.0。** 以下 v5 特性是承重依赖：

| 特性 | 用途 |
|---|---|
| User Properties | `x-outbox-id` / `x-outbox-aggkey` / `x-outbox-correlation-id` user property——消费端 `InboxReceipt` 去重键与关联元数据 |
| Session Expiry Interval | `PersistentSession` 的离线队列持久化（`MqttInboxOptions.SessionExpirySeconds`） |
| Reason codes | 发布失败映射为类型化错误（`PacketTooLarge`、`NotAuthorized`） |

MQTT 3.1.1 broker 会丢失去重身份——`x-outbox-id` 以 v5 user property 携带，
v3.1.1 会静默丢弃。在仅 v3 的 broker 上，`MqttInboxSubscriber` 会丢弃收到的
消息（无去重键）。单独的 `MqttOutboxDispatcher`（仅发布）在 v3.1.1 上仍可用。

## 可选 broker 能力

| 能力 | 缺失时行为 |
|---|---|
| 共享订阅（`$share/{group}/{filter}`） | `MqttInboxOptions.ShareGroup = null` 退化为普通订阅——每个实例都收到全部消息；`InboxReceipt` 去重仍保证正确性（仅多耗流量） |
| 离线消息队列 | broker 不支持持久会话时，订阅端离线期间的消息会丢——但 `IOutboxStore` 在 `MarkDelivered` 前保留消息，发送端可按 outbox 重试策略补投 |
| Payload > 64KB | `MqttOutboxOptions.MaxPayloadBytes` 客户端预检在接触 broker 前拒发，并提示走 claim-check |

`QualityOfService = 0` 是显式的有损模式：没有 PUBACK，outbox 可能在未确认 broker
接收时就标记消息已投递。需要 outbox 投递保障时应保持 QoS 1 或 2。发布端 payload
上限不约束订阅端入站消息；应配置 broker 大小限制，并在调用 handler 前校验负载。

## 配置

```csharp
services.AddPubSoftMqttOutboxDispatcher(o =>
{
    o.BrokerUri = "mqtt://broker:1883";   // TLS 用 mqtts://
    o.ClientId = "order-svc-out";
    o.Username = cfg["Mqtt:User"];        // 凭证走配置/环境变量，勿入库
    o.Password = cfg["Mqtt:Pass"];
    o.TopicPrefix = "ext/outbox/";
});

services.AddHostedService(sp => new MqttInboxSubscriber(
    new MqttInboxOptions
    {
        BrokerUri = "mqtt://broker:1883",
        Username = cfg["Mqtt:User"], Password = cfg["Mqtt:Pass"],
        TopicFilter = "ext/outbox/#",
        ShareGroup = "outbox-workers",      // EMQX 系共享订阅；不支持则置 null
        EventTypePrefix = "ext/outbox/",
        ConsumerName = "order-svc",         // InboxReceipt 去重身份——按逻辑消费者
        PersistentSession = true,           // + SessionExpirySeconds（默认 24h）离线持久
    },
    sp.GetRequiredService<IServiceScopeFactory>(),       // 逐消息 scope：inbox receipt 与
    (message, scoped, ct) =>                             // handler 共享同一 scoped DbContext/租户
        HandleEventAsync(scoped, message, ct)));
```

投递语义：QoS1 at-least-once。只有 receipt 与 handler 的事务状态共同提交时，
`InboxReceipt` 才能阻止已提交消息被重复处理；外部副作用仍需自身幂等或 outbox。
无 offset/回放语义——需要持久事件日志与回放请用专职 MQ（Kafka / NATS JetStream）。

context handler 重载接收 `InboxMessageContext`：持久 outbox 消息 id、aggregate key、
correlation id、事件类型与 payload。旧 `(eventType, payloadJson, ...)` 重载仍保留源兼容。
元数据只是传播证据；租户身份刻意缺席——是否信任或映射 producer 声称的租户数据是宿主
安全决策。

`StatusTracker` 是可选 init 属性，用于低基数进程内消费者诊断
（`new InboxConsumerStatusTracker("mqtt", "order-svc")`）。它只记录计数、时间戳与异常
类型名——绝不携带 payload、消息 id、租户键或异常消息——且不是持久水位或业务新鲜度 SLO。

`DispatchAsync` 成功仅表示 *broker* 已受理（PUBACK），不保证当时离线的订阅者
日后可补收。离线补收需同时满足：broker 支持持久会话 + 订阅端 `PersistentSession
= true` 并配 `SessionExpirySeconds`——这组编排责任在宿主侧，不在本包。
每个同时运行的 publisher/subscriber 都应使用唯一 `ClientId`；持久订阅会话则应在
同一逻辑消费者重启时保持 ID 稳定。

### 确认与失败语义

`MqttInboxSubscriber` 会关闭 MQTTnet 自动确认，仅在 inbox 登记与业务 handler
都完成后才发送 PUBACK/PUBREC。handler 或 inbox 失败时 MQTT 包保持未确认；MQTT
没有 NACK 包，因此 broker 重投通常依赖重连/会话状态，而不是立即 requeue。
持续性 poison message 因而可能需要宿主侧运维介入（修复消费者并重连/恢复会话）。
这里没有 broker 无关的 consumer-side DLQ 可配置；它既不同于 AMQP DLX/delivery-limit
拓扑，也不同于经 `IOutboxDeadLetterOperations` 检查的 producer 侧 outbox `DeadLetter` 行。
重连延迟带有有界对称抖动（`ReconnectJitterRatio`，默认 0.2 即 80%-120% 区间），broker 重启后副本群不会同步重连；比率设 0 可恢复固定节拍。

发布取消精确归因：超过 `PublishTimeout` 的发布以 `TimeoutException` 上浮——类型化的发布失败，outbox 会重试——调用方取消则原样传播，宿主停机不会被误读为 broker 故障，慢 broker 也不会被误读为放弃。
订阅器不会把失败的 outbox 消息静默确认后丢弃。缺少有效 `x-outbox-id` 的消息仍按
文档化策略 fail-fast 丢弃：它无法被安全去重。
