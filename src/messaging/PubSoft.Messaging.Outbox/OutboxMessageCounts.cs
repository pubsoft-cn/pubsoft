namespace PubSoft.Messaging.Outbox;

/// <summary>Durable low-cardinality outbox backlog counts by delivery state.</summary>
public sealed record OutboxMessageCounts
{
    /// <summary>Rows awaiting first dispatch.</summary>
    public long Pending { get; init; }
    /// <summary>Rows currently held under a processing lease.</summary>
    public long Processing { get; init; }
    /// <summary>Rows waiting for their next retry time.</summary>
    public long RetryScheduled { get; init; }
    /// <summary>Rows exhausted into dead letter.</summary>
    public long DeadLetter { get; init; }
    /// <summary>Rows marked delivered.</summary>
    public long Delivered { get; init; }
}
