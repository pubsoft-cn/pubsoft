namespace PubSoft.Messaging.Outbox;

/// <summary>Outcome of a controlled dead-letter requeue attempt.</summary>
public enum OutboxRequeueOutcome
{
    /// <summary>The row transitioned atomically from DeadLetter to Pending.</summary>
    Requeued = 0,
    /// <summary>No row is visible under the current tenant scope.</summary>
    NotFound = 1,
    /// <summary>The visible row is not currently in DeadLetter state.</summary>
    NotDeadLetter = 2
}
