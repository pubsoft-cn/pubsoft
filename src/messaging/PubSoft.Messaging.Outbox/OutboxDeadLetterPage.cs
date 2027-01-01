namespace PubSoft.Messaging.Outbox;

/// <summary>Paged metadata-only dead-letter query result.</summary>
/// <param name="Items">Current page.</param>
/// <param name="TotalCount">Exact total, or -1 when counting was skipped.</param>
public sealed record OutboxDeadLetterPage(
    IReadOnlyList<OutboxMessageSummary> Items,
    long TotalCount);
