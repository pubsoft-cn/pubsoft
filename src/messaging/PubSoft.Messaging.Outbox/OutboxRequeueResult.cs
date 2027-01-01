namespace PubSoft.Messaging.Outbox;

/// <summary>Result of a controlled requeue attempt.</summary>
/// <param name="Outcome">Machine-readable outcome.</param>
/// <param name="CurrentStatus">Visible current status when the row exists but was not requeued.</param>
public sealed record OutboxRequeueResult(
    OutboxRequeueOutcome Outcome,
    OutboxMessageStatus? CurrentStatus = null);
