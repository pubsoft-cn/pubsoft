---
purpose: PubSoft.Messaging.Amqp 包级宿主接入指南
audience: 接入方宿主开发者
owner: PubSoft maintainers
last-reviewed: 2026-12-31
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
| pub-sub 广播语义（默认） | 零订阅是正常态——事件类型尚无消费者绑定时干净发布，与向无消费组的 Kafka topic 生产同理；直连路由拓扑可 opt-in `mandatory` |
| AMQP headers | `x-outbox-id` / `x-outbox-aggkey` / `x-outbox-correlation-id`——消费端 `InboxReceipt` 去重键与链路关联 |

拓扑语义：outbox 消息是 pub-sub 广播拓扑下的领域事件。消费方自持订阅——每个消费者启动时自声明 exchange/queue/binding——因此"该事件类型尚无订阅者"是正常态而非误配。`Mandatory` 默认因而为 false：本拓扑下 mandatory=true 唯一可能命中的场景就是那个正常态，代价是每个无绑定事件类型烧光重试预算的徒劳死亡循环（缺失的绑定不会在重试窗口内自愈）加死信噪声。只有直连路由语义——平台为每个发布的 routing key 契约性保证有绑定队列——才 opt-in `Mandatory = true`，那里不可路由消息确属该响亮失败的误配。无论何种姿态的残余边界：broker 对同一 publish 按序先送 basic.return 再送 confirm，confirm 追踪会将其显形为发布失败；逃逸出该窗口的 return 只能记日志——行已确认。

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
    (message, scoped, ct) =>                            // handler 共享同一 scoped DbContext/租户
        HandleEventAsync(scoped, message, ct)));
```

IServiceScopeFactory 重载为每次投递创建 DI scope、在 scope 内解析
`IInboxMessageProcessor` 并把 scope 传给 handler——scoped（EF 后端）处理器保证每消息一个
scoped DbContext，单例订阅者不捕获任何上下文。IInboxMessageProcessor 重载仅适用于
singleton 安全的处理器；从根容器解析 scoped 处理器会在 ValidateScopes 下抛异常，或把
DbContext 钉在整个进程生命周期上。

context handler 重载接收 `InboxMessageContext`：持久 outbox 消息 id、aggregate key、
correlation id、事件类型与 payload。旧 `(eventType, payloadJson, ...)` 重载仍作为
源兼容适配层保留。元数据只是传播证据；租户身份刻意缺席——是否信任或映射 producer
声称的租户数据是宿主安全决策。

`StatusTracker` 是可选 init 属性，用于进程内消费者诊断：

```csharp
var tracker = new InboxConsumerStatusTracker("amqp", "order-svc");
// 由宿主 health/metrics 面注册或暴露 tracker.Snapshot()
new AmqpInboxSubscriber(options, scopeFactory, handler) { StatusTracker = tracker };
```

快照统计 received/processed/duplicate/failure/dropped-invalid，并记录时间戳与最近异常
类型名。它保持低基数且进程内——不是持久水位、不是业务新鲜度 SLO，也绝不携带 payload
或租户键。

订阅端手动 ack：`IInboxMessageProcessor` 返回（已处理或已登记 receipt）后才 ack。
handler 或 processor 失败会 reject + `requeue: true`，broker 会重新投递——毒消息
重投循环用死信 exchange 或 quorum 队列 `x-delivery-limit` 收敛（`QueueType`/
`DeliveryLimit`/`DeadLetterExchange` 选项）。用 reject 而非 nack，因为 RabbitMQ 4.3
起 `basic.nack` 重投不再计入 delivery-limit——reject 在所有版本都计数。这条 broker DLX/delivery-limit 路径是 consumer-side poison 收敛，与 producer 侧 outbox `DeadLetter` 行不同；后者经 `IOutboxDeadLetterOperations` 检查/重放。缺少
`x-outbox-id` header 的投递会被 ack 后丢弃（非 outbox 流量）。
`DeclareTopology = false` 切换为外部托管拓扑——队列须已存在并完成绑定。
连接级恢复委托给 RabbitMQ.Client automatic recovery；订阅端手写退避只覆盖
初次建立，以及 channel 在健康连接上独立死亡的情形（见 **恢复语义**）。
`ReconnectDelay` 带有有界对称抖动（`ReconnectJitterRatio`，默认 0.2 即 80%-120%
区间），副本群不会在初次建立或 channel 重建重试时同步冲击 broker；比率设 0
可恢复固定节拍。

## 恢复语义

dispatcher 与 subscriber 都显式固定开启 RabbitMQ.Client 的
`AutomaticRecoveryEnabled` 与 `TopologyRecoveryEnabled`。automatic recovery
是语义底座，不是附带行为。

- **发布端：** 连接断开期间 publish 快速失败，outbox 稍后重试。恢复完成后
  同一个 channel 实例自愈，已记录的 exchange 声明一并恢复。outbox 行能否
  标记 delivered 由 publisher confirms 决定，而不是由恢复机制决定。
- **订阅端：** 连接级丢失完全交给客户端恢复。恢复会重开同一逻辑 channel、
  重新声明已记录的 exchange/queue/binding 拓扑、重放 QoS 并恢复消费者订阅；
  重投递在同一 channel 上继续，订阅端不拆除连接、不重新订阅。
- **手写边界：** automatic recovery 无法完成首次连接/订阅，也永远不会恢复
  在连接保持健康时独立死亡的 channel——以及 channel 健康时被 broker 取消的
  消费者（队列被删除、管理端取消）。这些情形使用手写 `ReconnectDelay` 退避。
  独立死亡的 channel 在同一连接上替换，并按 `DeclareTopology` 重新执行
  拓扑/QoS/consumer 建立；被 broker 取消的消费者在原 channel 上原地重新订阅
  （`DeclareTopology` 开启时会重建队列）；被替换或半成品资源一律释放。由于
  socket 可能先于 channel/consumer 恢复完成而显示 open，收发两侧都跟踪连接
  恢复事件，不会把这个窗口误判为 channel 独立死亡。

channel 或连接断开时，未 ack 的投递会由 broker requeue 并重新投递——重复投递
是恢复的正常结果，`InboxReceipt` 去重仍然必需。恢复只是传输层自愈，不构成
投递保障：broker 可用性规划、死信拓扑与负载校验仍是宿主职责。

opt-in 的 `scripts/verify-amqp-chaos.sh` harness 会启动独立的 RabbitMQ 容器，
在发布/消费流量进行中将其 kill，再重启并验证 automatic recovery 能恢复发布端拓扑
与消费者订阅。同一 harness 还会经 Toxiproxy 代理 broker，并验证无 broker 重启情况下
上游 TCP reset 后的自动恢复。proxy disable/enable 循环会验证网络端点消失并恢复后的
自动恢复；对称 latency/jitter toxics 会验证退化网络下 confirm publish/consume 仍能完成。
downstream timeout toxic 会在 broker 已接收消息后 blackhole publisher confirm；重试同一
outbox row 因而产生重复 broker 投递，harness 会验证 EF-backed inbox 去重最终只触发一次
handler。它会变更 Docker 容器状态，因此有意不并入
常规 pre-push 门禁；release gate、tag-release workflow 与 manual/weekly AMQP Chaos workflow
会将其作为更重的可靠性层执行。

## 投递保障与边界

| 保障 | 机制 |
|---|---|
| broker 已接收消息 | publisher confirms；失败抛异常，outbox 重试 |
| 不可路由消息在拓扑需要时响亮显形 | opt-in `mandatory` return → `InvalidOperationException`；越过 confirm 窗口的 return 记日志。默认姿态：静默丢弃是正确的 pub-sub 语义——零订阅是正常态 |
| 消费端去重 | `x-outbox-id` header——与 MQTT 传输同一契约（`PubSoft.Messaging.Outbox.OutboxHeaders`） |
| 发布超时是可重试的发布失败而非放弃 | 发布取消精确归因：超过 `PublishTimeout` 抛 `TimeoutException`（outbox 重试），调用方取消原样传播——宿主停机不会被误读为 broker 故障，慢 broker 也不会被误读为放弃 |

宿主保留职责：vhost 与凭据保管、接入 `AmqpInboxSubscriber` 的事件 handler、
毒消息死信拓扑、broker 侧保留策略，以及 broker/网络可用性规划。拓扑声明为
opt-out——订阅端默认自行声明 exchange/queue/binding，`DeclareTopology` 关闭时
改由外部托管。Outbox 发布端的 `MaxPayloadBytes` 不限制入站消息；应配置 broker
消息大小上限，并在处理不可信发布方的数据前校验事件负载大小。

## API surface

机器维护的完整公开 API 面以 [English README](README.md) 中的生成块为准；本地化页面不复制机器块，避免双语漂移。
