namespace PubSoft.Messaging.Outbox;

/// <summary>Metadata-only operator view of one outbox message. Payload bytes are deliberately absent.</summary>
public sealed record OutboxMessageSummary
{
    /// <summary>Snowflake message id.</summary>
    public required long Id { get; init; }
    /// <summary>Tenant partition; null for host-scope rows.</summary>
    public required long? TenantId { get; init; }
    /// <summary>Event contract key.</summary>
    public required string EventType { get; init; }
    /// <summary>Producer-side target-module hint, when present.</summary>
    public string? TargetModule { get; init; }
    /// <summary>Aggregate ordering/ownership hint, when present.</summary>
    public string? AggregateKey { get; init; }
    /// <summary>Opaque correlation id, when present.</summary>
    public string? CorrelationId { get; init; }
    /// <summary>When the domain event occurred.</summary>
    public required DateTimeOffset OccurredAt { get; init; }
    /// <summary>Current delivery state.</summary>
    public required OutboxMessageStatus Status { get; init; }
    /// <summary>Attempts consumed by the current delivery campaign.</summary>
    public required int AttemptCount { get; init; }
    /// <summary>Attempts allowed before dead-lettering.</summary>
    public required int MaxAttempts { get; init; }
    /// <summary>Next scheduled retry time, when any.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
    /// <summary>Successful delivery time, when any.</summary>
    public DateTimeOffset? DeliveredAt { get; init; }
    /// <summary>Error code of the most recent failed attempt.</summary>
    public string? LastErrorCode { get; init; }
    /// <summary>Number of operator-controlled requeues.</summary>
    public required int RequeueCount { get; init; }
    /// <summary>When the latest operator requeue happened.</summary>
    public DateTimeOffset? LastRequeuedAt { get; init; }
    /// <summary>Operator-supplied reason of the latest requeue.</summary>
    public string? LastRequeueReason { get; init; }
}
