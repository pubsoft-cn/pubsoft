namespace PubSoft.Messaging.Amqp;

/// <summary>Options for the AMQP (RabbitMQ) inbox subscriber (consumer side of the outbox transport).</summary>
public sealed class AmqpInboxOptions
{
    /// <summary>Broker URI (amqp://user:pass@host:port/vhost or amqps:// for TLS).</summary>
    public string BrokerUri { get; set; } = "amqp://guest:guest@localhost:5672/";
    /// <summary>Durable queue the subscriber consumes; declared when <see cref="DeclareTopology"/> is on.</summary>
    public string Queue { get; set; } = "pubsoft.outbox.inbox";
    /// <summary>Exchange the queue binds to; declared when <see cref="DeclareTopology"/> is on.</summary>
    public string Exchange { get; set; } = "pubsoft.outbox";
    /// <summary>Exchange type used when declaring <see cref="Exchange"/>.</summary>
    public string ExchangeType { get; set; } = RabbitMQ.Client.ExchangeType.Topic;
    /// <summary>Binding key -- the default "outbox.#" matches the outbox dispatcher's routing keys.</summary>
    public string BindingKey { get; set; } = "outbox.#";
    /// <summary>
    /// Whether the subscriber declares exchange/queue/binding itself. Disable when broker
    /// topology is managed externally; the queue must then already exist and be bound.
    /// </summary>
    public bool DeclareTopology { get; set; } = true;
    /// <summary>Consumer identity for InboxReceipt dedup (per logical consumer, not per instance).</summary>
    public string ConsumerName { get; set; } = "default";
    /// <summary>Unacked deliveries the broker may push at once (prefetch).</summary>
    public ushort PrefetchCount { get; set; } = 16;
    /// <summary>Backoff after an initial connection/subscription failure or an independent-channel rebuild failure.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Bounded symmetric jitter ratio applied to <see cref="ReconnectDelay"/> so replicas do not
    /// retry initial establishment or channel rebuild in lockstep. 0 disables jitter; 0.2 samples the 80%-120% band.
    /// </summary>
    public double ReconnectJitterRatio { get; set; } = 0.2;
    /// <summary>Prefix stripped from the routing key to derive the event type; empty -> full key used.</summary>
    public string EventTypePrefix { get; set; } = "outbox.";

    /// <summary>
    /// Queue type for the declared inbox queue (e.g. "quorum"). Required for
    /// <see cref="DeliveryLimit"/>; classic queues cannot count deliveries.
    /// </summary>
    public string? QueueType { get; set; }
    /// <summary>
    /// Poison bound: maximum deliveries before the broker drops or dead-letters the
    /// message (quorum queues only - requires <see cref="QueueType"/> = "quorum").
    /// Without a bound, a poisoned message nacked with requeue loops forever.
    /// </summary>
    public int? DeliveryLimit { get; set; }
    /// <summary>
    /// Dead-letter exchange for messages the broker discards (delivery-limit excess,
    /// TTL expiry, or a non-requeue nack). Pair with <see cref="DeliveryLimit"/> so
    /// converged poison lands somewhere inspectable instead of vanishing.
    /// </summary>
    public string? DeadLetterExchange { get; set; }
    /// <summary>Routing key used when dead-lettering; the queue name when unset.</summary>
    public string? DeadLetterRoutingKey { get; set; }

    internal AmqpInboxOptions CloneAndValidate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(BrokerUri);
        var uri = new Uri(BrokerUri, UriKind.Absolute);
        if (uri.Scheme is not ("amqp" or "amqps"))
            throw new ArgumentException("BrokerUri scheme must be amqp:// or amqps://.", nameof(BrokerUri));
        ArgumentException.ThrowIfNullOrWhiteSpace(Queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(ConsumerName);
        if (DeclareTopology)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Exchange);
            ArgumentException.ThrowIfNullOrWhiteSpace(BindingKey);
        }
        ArgumentOutOfRangeException.ThrowIfEqual(PrefetchCount, (ushort)0);
        if (ReconnectDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ReconnectDelay), "Reconnect delay must not be negative.");
        if (!double.IsFinite(ReconnectJitterRatio) || ReconnectJitterRatio is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(ReconnectJitterRatio), "Reconnect jitter ratio must be a finite value between 0 and 1.");
        ArgumentNullException.ThrowIfNull(EventTypePrefix);
        if (DeliveryLimit is <= 0)
            throw new ArgumentOutOfRangeException(nameof(DeliveryLimit), "Delivery limit must be positive.");
        if (DeliveryLimit is not null && !string.Equals(QueueType, "quorum", StringComparison.Ordinal))
            throw new ArgumentException("DeliveryLimit requires QueueType = \"quorum\" - only quorum queues count deliveries.", nameof(DeliveryLimit));
        return (AmqpInboxOptions)MemberwiseClone();
    }
}
