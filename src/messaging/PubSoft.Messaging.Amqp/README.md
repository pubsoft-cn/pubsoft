---
purpose: package-level hosting guide for PubSoft.Messaging.Amqp
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-12-31
---

# PubSoft.Messaging.Amqp

AMQP 0-9-1 (RabbitMQ) transport for the PubSoft transactional outbox —
`AmqpOutboxDispatcher` publishes `OutboxMessage` payloads to
`{RoutingKeyPrefix}{EventType}` on a declared durable exchange, with publisher
confirms acking broker acceptance before the outbox marks the row delivered;
`AmqpInboxSubscriber` consumes them through `IInboxMessageProcessor` with
`InboxReceipt` dedup.

## Broker requirements

Tested against RabbitMQ 4.x. The dispatcher relies on:

| Feature | Used for |
|---|---|
| Publisher confirms | at-least-once delivery — `DispatchAsync` only returns after the broker acks |
| pub-sub broadcast semantics (default) | zero subscribers is a normal state — events publish cleanly with no consumer bound yet, exactly like producing to a Kafka topic with no consumer group; opt-in `mandatory` for direct-routing topologies |
| AMQP headers | `x-outbox-id` / `x-outbox-aggkey` / `x-outbox-correlation-id` — consumer-side `InboxReceipt` dedup key and trace correlation |

Topology semantics: outbox messages are domain events in pub-sub broadcast topology. Consumers own their subscriptions — each consumer declares its own exchange/queue/binding at startup — so "no subscriber for this event type yet" is a normal state, not a misconfiguration. The `Mandatory` default is therefore false: with mandatory=true in this topology the only scenario the flag can ever hit is that normal state, and the cost is a futile retry death loop per unbound event type (a missing binding never heals itself within the retry budget) plus dead-letter noise. Opt into `Mandatory = true` only for direct-routing semantics where the platform contractually guarantees a bound queue for every published routing key — there an unroutable message genuinely is a misconfiguration worth failing loudly. The residual boundary either way: broker ordering delivers basic.return before the confirm for the same publish and confirm tracking surfaces it as a publish failure, but a return escaping that window can only be logged because the row is already confirmed.

Delivery semantics: publisher-confirm at-least-once. `InboxReceipt` prevents
reprocessing after the receipt and handler's transactional state commit together;
external side effects still need their own idempotency or outbox. Message header
values surface as `byte[]` (AMQP `longstr`) to consumers — decode as UTF-8.

## Configuration

```csharp
services.AddPubSoftAmqpOutboxDispatcher(o =>
{
    o.BrokerUri = "amqp://user:pass@broker:5672/vhost";   // amqps:// for TLS
    o.Exchange = "pubsoft.outbox";                        // declared durable topic
    o.RoutingKeyPrefix = "outbox.";                       // key = prefix + EventType
});

services.AddHostedService(sp => new AmqpInboxSubscriber(
    new AmqpInboxOptions
    {
        BrokerUri = "amqp://user:pass@broker:5672/vhost",
        Queue = "order-svc.outbox.inbox",                 // durable; declared when DeclareTopology is on
        Exchange = "pubsoft.outbox",
        BindingKey = "outbox.#",                          // matches the publisher's routing keys
        ConsumerName = "order-svc",                       // InboxReceipt dedup identity — per logical consumer
        PrefetchCount = 16,
    },
    sp.GetRequiredService<IServiceScopeFactory>(),        // scope per message: inbox receipt and
    (message, scoped, ct) =>                              // handler share one scoped DbContext/tenant
        HandleEventAsync(scoped, message, ct)));
```

The IServiceScopeFactory overload creates a DI scope per delivery, resolves
`IInboxMessageProcessor` inside it, and hands the scope to your handler — scoped (EF-backed)
processors keep one scoped DbContext per message and nothing is captured by the singleton
subscriber. The IInboxMessageProcessor overload remains for singleton-safe processors only;
resolving a scoped processor from the root provider fails under ValidateScopes or pins a
DbContext for the process lifetime.

The context-handler overload receives `InboxMessageContext` with the durable outbox
message id, aggregate key, correlation id, event type, and payload. The legacy
`(eventType, payloadJson, ...)` overloads remain source-compatible adapters. Metadata is
propagation evidence only; tenant identity is deliberately absent because trusting or
mapping producer-claimed tenant data is a host security decision.

`StatusTracker` is an optional init property for process-local consumer diagnostics:

```csharp
var tracker = new InboxConsumerStatusTracker("amqp", "order-svc");
// register/expose tracker.Snapshot() through the host health or metrics surface
new AmqpInboxSubscriber(options, scopeFactory, handler) { StatusTracker = tracker };
```

The snapshot counts received/processed/duplicate/failure/dropped-invalid deliveries and
records timestamps plus the last exception type name only. It is low-cardinality and
process-local — not a durable watermark, not a business freshness SLO, and never a payload
or tenant-key carrier.

The subscriber consumes with manual ack: a delivery is acked only after
`IInboxMessageProcessor` completes (handled or already receipted). Handler or
processor failures reject with `requeue: true`, so the broker redelivers — bound
poison-message redelivery loops with a dead-letter exchange or a quorum-queue
`x-delivery-limit` (`QueueType`/`DeliveryLimit`/`DeadLetterExchange` options). We
reject rather than nack because `basic.nack` requeue stopped counting toward the
limit in RabbitMQ 4.3 — reject is counted on every version. This broker DLX/delivery-limit
path is consumer-side poison containment and is distinct from producer-side outbox
`DeadLetter` rows, which are inspected/requeued through `IOutboxDeadLetterOperations`.
Deliveries without
an `x-outbox-id` header are acked and dropped (not outbox traffic). `DeclareTopology = false` switches to
externally-managed topology — the queue must then already exist and be bound.
Connection-level recovery is delegated to RabbitMQ.Client automatic recovery; the
subscriber's handwritten backoff covers only initial establishment and an
independently dead channel (see **Recovery semantics**). `ReconnectDelay` carries
bounded symmetric jitter (`ReconnectJitterRatio`, default 0.2 = the 80%-120% band)
so a replica fleet does not retry initial establishment or channel rebuild in
lockstep; set the ratio to 0 for a deterministic cadence.

## Recovery semantics

Both the dispatcher and the subscriber pin RabbitMQ.Client `AutomaticRecoveryEnabled`
and `TopologyRecoveryEnabled` on explicitly. Automatic recovery is load-bearing,
not incidental.

- **Publisher:** while the connection is down, publishes fail fast and the outbox
  retries. Recovery heals the same channel instance, including its recorded exchange
  declaration. Publisher confirms — not recovery mechanics — decide whether an
  outbox row may be marked delivered.
- **Subscriber:** connection-level loss is left to the client. Recovery reopens the
  same logical channel, redeclares the recorded exchange/queue/binding topology,
  reapplies QoS, and restores the consumer subscription; redeliveries resume
  without the subscriber tearing down the connection or resubscribing.
- **Manual boundary:** automatic recovery cannot perform the initial connect or
  subscribe, and it never restores a channel that dies independently while its
  connection remains healthy — nor a consumer the broker cancels on an otherwise
  healthy channel (queue deleted, management cancel). Those cases use the handwritten
  `ReconnectDelay` backoff. An independently dead channel is replaced on the same
  connection, with topology/QoS/consumer setup applied according to `DeclareTopology`;
  a broker-cancelled consumer is resubscribed in place (recreating the queue when
  `DeclareTopology` is on); replaced or partially created resources are disposed.
  Because the socket can report open before channel and consumer recovery finishes,
  both sides follow connection recovery events instead of misclassifying that window
  as independent channel death.

Unacknowledged deliveries are requeued and redelivered by the broker when a channel
or connection drops, so duplicates are a normal recovery outcome and `InboxReceipt`
dedup remains required. Recovery is transport healing, not a delivery guarantee:
broker availability planning, dead-letter topology, and payload validation remain
host responsibilities.

The opt-in `scripts/verify-amqp-chaos.sh` harness starts an isolated RabbitMQ container,
kills it while publish/consume traffic is active, restarts it, and verifies that automatic
recovery heals publisher topology and the consumer subscription. The same harness also puts
the broker behind Toxiproxy and proves recovery from an upstream TCP reset without a broker
restart. A proxy disable/enable cycle proves recovery when the network endpoint disappears and
returns, while symmetric latency/jitter toxics prove confirmed publish/consume still complete
under a degraded network. A downstream timeout toxic blackholes publisher confirms after broker
acceptance; retrying the same outbox row then creates duplicate broker deliveries, and the harness
verifies that EF-backed inbox dedup collapses them to one handler invocation. It is intentionally separate
from the normal pre-push gate because it mutates Docker container state; the release gate, tag-release workflow,
and manual/weekly AMQP Chaos workflow run it as the heavier reliability tier.

## Delivery guarantees and residuals

| Guarantee | Mechanism |
|---|---|
| Broker accepted the message | publisher confirms; failures throw and the outbox retries |
| Unroutable messages surface loudly when the topology calls for it | opt-in `mandatory` return → `InvalidOperationException`; a return racing past the confirm window is logged. Default posture: silent drop is the correct pub-sub semantic — zero subscribers is normal |
| Consumer dedup | `x-outbox-id` header — identical contract to the MQTT transport (`PubSoft.Messaging.Outbox.OutboxHeaders`) |
| Publish timeout is a retryable publish failure, never abandonment | publish cancellation is attributed exactly: exceeding `PublishTimeout` throws `TimeoutException` (the outbox retries), while caller cancellation propagates as-is — host shutdown is never misread as broker sickness and a slow broker is never misread as abandonment |

Residual host responsibilities: vhost/credential custody, the event handler
wired to `AmqpInboxSubscriber`, dead-letter topology for poison messages,
broker-side retention policies, and broker/network availability planning. The
outbox publisher's `MaxPayloadBytes` does not limit inbound deliveries; configure
broker-side message limits and validate event-specific payload size before
processing untrusted producers. Topology declaration is opt-out — the subscriber
declares exchange/queue/binding itself unless `DeclareTopology` is disabled.

## API surface

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**Registration**

| Method |
|---|---|
| `AddPubSoftAmqpOutboxDispatcher` |

**(options & records)**

`BindingKey`, `BrokerUri`, `ConsumerName`, `DeadLetterExchange`, `DeadLetterRoutingKey`, `DeclareTopology`, `DeliveryLimit`, `EventTypePrefix`, `Exchange`, `ExchangeType`, `Mandatory`, `MaxPayloadBytes`, `PrefetchCount`, `PublishTimeout`, `Queue`, `QueueType`, `ReconnectDelay`, `ReconnectJitterRatio`, `RoutingKeyPrefix`, `StatusTracker`

<!-- pubsoft:api-surface:end -->
