namespace PubSoft.Messaging.Amqp;

/// <summary>Options for the AMQP (RabbitMQ) outbox dispatcher.</summary>
public sealed class AmqpOutboxOptions
{
    /// <summary>Broker URI (amqp://user:pass@host:port/vhost or amqps:// for TLS).</summary>
    public string BrokerUri { get; set; } = "amqp://guest:guest@localhost:5672/";
    /// <summary>Exchange events publish to; declared idempotently as durable.</summary>
    public string Exchange { get; set; } = "pubsoft.outbox";
    /// <summary>Exchange type used when declaring <see cref="Exchange"/>.</summary>
    public string ExchangeType { get; set; } = RabbitMQ.Client.ExchangeType.Topic;
    /// <summary>Routing-key prefix -- events publish to {RoutingKeyPrefix}{EventType}.</summary>
    public string RoutingKeyPrefix { get; set; } = "outbox.";
    /// <summary>
    /// Publish with the mandatory flag so the broker returns unroutable messages instead of
    /// dropping them. Default false: outbox messages are domain events in pub-sub broadcast
    /// topology, where consumers own their subscriptions (each consumer declares its own
    /// exchange/queue/binding at startup) and "no subscriber for this event type yet" is a
    /// normal state, not a misconfiguration - the event is a fact published to whoever cares,
    /// exactly like producing to a Kafka topic with no consumer group. With mandatory=true in
    /// that topology the only scenario the flag can ever hit is that normal state, and the
    /// cost is real: every unbound event type burns the full retry budget in a futile death
    /// loop (a missing binding never heals itself within seconds) and accumulates dead
    /// letters. Opt back into true only for direct-routing semantics where every published
    /// routing key is contractually guaranteed a bound queue by the platform - there an
    /// unroutable message genuinely is a misconfiguration worth failing loudly. Even then,
    /// observe the residual boundary: broker ordering delivers basic.return before the
    /// confirm for the same publish, and confirm tracking surfaces it as a publish failure,
    /// but a return escaping that window can only be logged - the row is already confirmed.
    /// </summary>
    public bool Mandatory { get; set; }
    /// <summary>Maximum payload bytes allowed per message; larger payloads must use claim-check upstream.</summary>
    public int MaxPayloadBytes { get; set; } = 1_048_576;
    /// <summary>Publish + broker-confirm wait timeout.</summary>
    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(10);

    internal AmqpOutboxOptions CloneAndValidate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(BrokerUri);
        var uri = new Uri(BrokerUri, UriKind.Absolute);
        if (uri.Scheme is not ("amqp" or "amqps"))
            throw new ArgumentException("BrokerUri scheme must be amqp:// or amqps://.", nameof(BrokerUri));
        ArgumentException.ThrowIfNullOrWhiteSpace(Exchange);
        ArgumentNullException.ThrowIfNull(RoutingKeyPrefix);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPayloadBytes);
        if (PublishTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(PublishTimeout), "Publish timeout must be positive.");
        return (AmqpOutboxOptions)MemberwiseClone();
    }
}
