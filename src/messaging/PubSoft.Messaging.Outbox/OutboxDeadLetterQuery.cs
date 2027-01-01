namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Filter object for dead-letter operator queries. New dimensions should arrive here rather than as
/// new method parameters. All metadata filters are exact matches; payload text is never searched.
/// </summary>
public sealed class OutboxDeadLetterQuery
{
    /// <summary>Exact event contract key filter.</summary>
    public string? EventType { get; set; }
    /// <summary>Exact aggregate-key filter.</summary>
    public string? AggregateKey { get; set; }
    /// <summary>Exact correlation-id filter.</summary>
    public string? CorrelationId { get; set; }
    /// <summary>Rows that occurred at or after this instant.</summary>
    public DateTimeOffset? OccurredAfter { get; set; }
    /// <summary>Rows that occurred at or before this instant.</summary>
    public DateTimeOffset? OccurredBefore { get; set; }
    /// <summary>Rows to skip; implementations clamp deep offsets.</summary>
    public int Skip { get; set; }
    /// <summary>Page size; implementations clamp to a bounded maximum.</summary>
    public int Take { get; set; } = 50;
    /// <summary>Explicit platform-operator opt-in to cross-tenant visibility.</summary>
    public bool IncludeAllTenants { get; set; }
    /// <summary>When false the exact count is skipped and TotalCount reports -1.</summary>
    public bool IncludeTotalCount { get; set; } = true;
}
