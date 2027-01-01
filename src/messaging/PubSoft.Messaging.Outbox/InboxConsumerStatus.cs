namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Low-cardinality diagnostics snapshot for one logical inbox consumer in the current process.
/// Counts aggregate across tenants and messages by design; no tenant keys, message ids, payloads,
/// or exception messages ever appear here.
/// </summary>
public sealed record InboxConsumerStatus
{
    /// <summary>Transport token supplied by the host/subscriber (for example amqp or mqtt).</summary>
    public required string Transport { get; init; }
    /// <summary>Logical inbox consumer name used in dedup receipts.</summary>
    public required string ConsumerName { get; init; }
    /// <summary>When this tracker was created in the current process.</summary>
    public DateTimeOffset StartedAtUtc { get; init; }
    /// <summary>Last time the subscriber loop reported itself alive.</summary>
    public DateTimeOffset? LastHeartbeatUtc { get; init; }
    /// <summary>Last time any delivery was seen, including invalid undeduplicable deliveries.</summary>
    public DateTimeOffset? LastReceivedUtc { get; init; }
    /// <summary>Last time a previously unseen message was processed successfully.</summary>
    public DateTimeOffset? LastProcessedUtc { get; init; }
    /// <summary>Last time a delivery was admitted as an existing inbox receipt duplicate.</summary>
    public DateTimeOffset? LastDuplicateUtc { get; init; }
    /// <summary>Last time processing failed.</summary>
    public DateTimeOffset? LastFailureUtc { get; init; }
    /// <summary>Last time an undeduplicable delivery was acknowledged and dropped.</summary>
    public DateTimeOffset? LastDroppedInvalidUtc { get; init; }
    /// <summary>Total deliveries seen, including duplicates and invalid undeduplicable deliveries.</summary>
    public long TotalReceived { get; init; }
    /// <summary>Total previously unseen messages processed successfully.</summary>
    public long TotalProcessed { get; init; }
    /// <summary>Total deliveries admitted as existing inbox receipt duplicates.</summary>
    public long TotalDuplicates { get; init; }
    /// <summary>Total processing failures.</summary>
    public long TotalFailures { get; init; }
    /// <summary>Total invalid undeduplicable deliveries acknowledged and dropped.</summary>
    public long TotalDroppedInvalid { get; init; }
    /// <summary>Consecutive processing failures; resets on the next processed or duplicate delivery.</summary>
    public int ConsecutiveFailures { get; init; }
    /// <summary>Exception type name of the last processing failure - type name only, never message text.</summary>
    public string? LastErrorType { get; init; }
}
