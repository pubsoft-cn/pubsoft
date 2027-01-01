namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Operator surface for durable outbox backlog and dead-letter rows. Query operations are metadata-only;
/// payload access is a separate explicit method because event payloads can carry business-sensitive data.
/// Replay is always controlled and explicit - implementations must never auto-replay dead letters.
/// </summary>
public interface IOutboxDeadLetterOperations
{
    /// <summary>Queries dead-letter rows using metadata only.</summary>
    Task<OutboxDeadLetterPage> QueryDeadLettersAsync(
        OutboxDeadLetterQuery query,
        CancellationToken cancellationToken = default);
    /// <summary>Returns durable backlog counts by delivery state.</summary>
    Task<OutboxMessageCounts> GetCountsAsync(
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default);
    /// <summary>Reads one dead-letter payload for authorized operator inspection; missing and cross-tenant rows are indistinguishable.</summary>
    Task<OutboxMessagePayload?> GetPayloadAsync(
        long messageId,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default);
    /// <summary>Atomically requeues one visible dead-letter row and records the operator reason on the row.</summary>
    Task<OutboxRequeueResult> RequeueAsync(
        long messageId,
        string reason,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default);
}
