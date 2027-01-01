---
purpose: package-level hosting guide for PubSoft.Messaging.Mqtt
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Messaging.Mqtt

MQTT transport for the PubSoft transactional outbox — `MqttOutboxDispatcher` publishes
`OutboxMessage` payloads to `{TopicPrefix}{EventType}`; `MqttInboxSubscriber` consumes
them through `IInboxMessageProcessor` with `InboxReceipt` dedup.

## Broker requirements

**MQTT 5.0 required.** The following v5 features are load-bearing:

| Feature | Used for |
|---|---|
| User Properties | `x-outbox-id` / `x-outbox-aggkey` / `x-outbox-correlation-id` user properties — consumer-side `InboxReceipt` dedup key and correlation metadata |
| Session Expiry Interval | offline-queue durability for `PersistentSession` (`MqttInboxOptions.SessionExpirySeconds`) |
| Reason codes | publish failures surface as typed errors (`PacketTooLarge`, `NotAuthorized`) |

MQTT 3.1.1 brokers lose the dedup identity — `x-outbox-id` rides as a v5 user
property that v3.1.1 silently drops. On a v3-only broker, `MqttInboxSubscriber`
discards received messages (no dedup key). The `MqttOutboxDispatcher` alone
still works on v3.1.1.

## Optional broker capabilities

| Capability | Behavior when absent |
|---|---|
| Shared subscriptions (`$share/{group}/{filter}`) | Set `MqttInboxOptions.ShareGroup = null` — falls back to a normal subscription (each instance receives every message; dedup still correct via InboxReceipt) |
| Offline message queue | Without a persistent-session-capable broker, messages published while the subscriber is down are lost — `IOutboxStore` retains them until `MarkDelivered`, so the publisher may redeliver per outbox retry policy |
| Payload size > 64KB | `MqttOutboxOptions.MaxPayloadBytes` client-side pre-check rejects with a claim-check hint before the broker is involved |

`QualityOfService = 0` is an explicit lossy mode: there is no PUBACK, so the
outbox may mark a message delivered without broker acceptance confirmation.
Keep QoS at 1 or 2 when the outbox delivery guarantee is required. The publisher
payload limit does not constrain inbound subscriber messages; configure a broker
maximum and validate payload size before invoking handlers.

## Configuration

```csharp
services.AddPubSoftMqttOutboxDispatcher(o =>
{
    o.BrokerUri = "mqtt://broker:1883";   // mqtts:// for TLS
    o.ClientId = "order-svc-out";
    o.Username = cfg["Mqtt:User"];        // credentials via config/env, never in source
    o.Password = cfg["Mqtt:Pass"];
    o.TopicPrefix = "ext/outbox/";
});

services.AddHostedService(sp => new MqttInboxSubscriber(
    new MqttInboxOptions
    {
        BrokerUri = "mqtt://broker:1883",
        Username = cfg["Mqtt:User"], Password = cfg["Mqtt:Pass"],
        TopicFilter = "ext/outbox/#",
        ShareGroup = "outbox-workers",      // EMQX-style shared subscription; null if unsupported
        EventTypePrefix = "ext/outbox/",
        ConsumerName = "order-svc",         // InboxReceipt dedup identity — per logical consumer
        PersistentSession = true,           // + SessionExpirySeconds (default 24h) for offline durability
    },
    sp.GetRequiredService<IServiceScopeFactory>(),       // scope per message: inbox receipt and
    (message, scoped, ct) =>                             // handler share one scoped DbContext/tenant
        HandleEventAsync(scoped, message, ct)));
```

Delivery semantics: QoS1 at-least-once. `InboxReceipt` prevents reprocessing
after the receipt and handler's transactional state commit together; external
side effects still need their own idempotency or outbox. No offset/replay — for
durable event log with replay use a dedicated broker (Kafka / NATS JetStream).

The context-handler overload receives `InboxMessageContext` with the durable outbox
message id, aggregate key, correlation id, event type, and payload. Legacy
`(eventType, payloadJson, ...)` overloads remain for source compatibility. Metadata is
propagation evidence only; tenant identity is deliberately absent because trusting or
mapping producer-claimed tenant data is a host security decision.

`StatusTracker` is an optional init property for low-cardinality process-local consumer
diagnostics (`new InboxConsumerStatusTracker("mqtt", "order-svc")`). It records counts,
timestamps, and exception type names only — never payloads, message ids, tenant keys, or
exception messages — and is not a durable watermark or business freshness SLO.

A successful `DispatchAsync` means the *broker* accepted the message (PUBACK); it
does not guarantee a subscriber that was offline can ever receive it. Offline
catch-up needs BOTH a persistent-session-capable broker AND the subscriber's
`PersistentSession = true` with `SessionExpirySeconds` — the wiring responsibility
is the host's, not this package's.
Use a unique `ClientId` for every concurrently active publisher/subscriber; for
persistent subscriber sessions, keep that ID stable across restarts of the same
logical consumer.

### Acknowledgement and failure semantics

`MqttInboxSubscriber` disables MQTTnet auto-acknowledgement and sends PUBACK/PUBREC
only after inbox admission and the application handler complete. A handler or inbox
failure leaves the MQTT packet unacknowledged; MQTT has no NACK packet, so broker
redelivery normally depends on reconnect/session state rather than immediate requeue.
Persistent poison messages can therefore require host-side operational intervention
(fixing the consumer and reconnecting/recovering the session). There is no broker-independent
consumer-side DLQ to configure here; this is different both from AMQP DLX/delivery-limit
topology and from producer-side outbox `DeadLetter` rows inspected through
`IOutboxDeadLetterOperations`. The subscriber does
not silently acknowledge-and-drop failed outbox messages. Messages without a valid
`x-outbox-id` remain a documented fail-fast drop: they cannot be deduplicated safely.
The reconnect delay carries bounded symmetric jitter (`ReconnectJitterRatio`, default 0.2 = the 80%-120% band) so a replica fleet does not reconnect in lockstep after a broker restart; set the ratio to 0 for a deterministic cadence.

Publish cancellation is attributed exactly: a publish that exceeds `PublishTimeout` surfaces as `TimeoutException` — a typed publish failure the outbox retries — while caller cancellation propagates as-is, so host shutdown is never misread as broker sickness and a slow broker is never misread as abandonment.

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftMqttOutboxDispatcher` |

**(options & records)**

`BrokerUri`, `ClientId`, `ConsumerName`, `EventTypePrefix`, `MaxPayloadBytes`, `Password`, `PersistentSession`, `PublishTimeout`, `QualityOfService`, `ReconnectDelay`, `ReconnectJitterRatio`, `SessionExpirySeconds`, `ShareGroup`, `StatusTracker`, `TopicFilter`, `TopicPrefix`, `Username`

<!-- pubsoft:api-surface:end -->
