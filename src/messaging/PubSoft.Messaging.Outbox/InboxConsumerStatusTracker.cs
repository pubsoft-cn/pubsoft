namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Thread-safe recorder behind <see cref="InboxConsumerStatus"/> snapshots. One tracker represents
/// one logical consumer in one process; hosts expose snapshots through their own health/metrics surface.
/// </summary>
public sealed class InboxConsumerStatusTracker
{
    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private readonly string _transport;
    private readonly string _consumerName;
    private readonly DateTimeOffset _startedAtUtc;
    private DateTimeOffset? _lastHeartbeatUtc;
    private DateTimeOffset? _lastReceivedUtc;
    private DateTimeOffset? _lastProcessedUtc;
    private DateTimeOffset? _lastDuplicateUtc;
    private DateTimeOffset? _lastFailureUtc;
    private DateTimeOffset? _lastDroppedInvalidUtc;
    private long _totalReceived;
    private long _totalProcessed;
    private long _totalDuplicates;
    private long _totalFailures;
    private long _totalDroppedInvalid;
    private int _consecutiveFailures;
    private string? _lastErrorType;

    /// <summary>Creates a tracker for one low-cardinality logical consumer identity.</summary>
    public InboxConsumerStatusTracker(string transport, string consumerName, TimeProvider? timeProvider = null)
    {
        _transport = ValidateBounded(transport, nameof(transport), 32);
        _consumerName = ValidateBounded(consumerName, nameof(consumerName), 128);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _startedAtUtc = _timeProvider.GetUtcNow();
    }

    /// <summary>Marks the subscriber loop as alive. This is process-loop liveness, not message progress.</summary>
    public void RecordHeartbeat()
    {
        lock (_sync)
            _lastHeartbeatUtc = _timeProvider.GetUtcNow();
    }

    /// <summary>Records any delivery before dedup validation.</summary>
    public void RecordReceived()
    {
        lock (_sync)
        {
            _lastReceivedUtc = _timeProvider.GetUtcNow();
            _totalReceived++;
        }
    }

    /// <summary>Records successful processing of a previously unseen message.</summary>
    public void RecordProcessed()
    {
        lock (_sync)
        {
            _lastProcessedUtc = _timeProvider.GetUtcNow();
            _totalProcessed++;
            _consecutiveFailures = 0;
        }
    }

    /// <summary>Records a delivery admitted as already receipted.</summary>
    public void RecordDuplicate()
    {
        lock (_sync)
        {
            _lastDuplicateUtc = _timeProvider.GetUtcNow();
            _totalDuplicates++;
            _consecutiveFailures = 0;
        }
    }

    /// <summary>Records a processing failure; <paramref name="errorType"/> is the exception type name only.</summary>
    public void RecordFailure(string errorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorType);
        if (errorType.Length > 128 || errorType.Any(char.IsControl))
            throw new ArgumentException("Error type names must be at most 128 non-control characters.", nameof(errorType));
        lock (_sync)
        {
            _lastFailureUtc = _timeProvider.GetUtcNow();
            _totalFailures++;
            _consecutiveFailures++;
            _lastErrorType = errorType;
        }
    }

    /// <summary>Records an invalid undeduplicable delivery that was acknowledged and dropped.</summary>
    public void RecordDroppedInvalid()
    {
        lock (_sync)
        {
            _lastDroppedInvalidUtc = _timeProvider.GetUtcNow();
            _totalDroppedInvalid++;
        }
    }

    /// <summary>Point-in-time snapshot; mutable state is copied under the lock.</summary>
    public InboxConsumerStatus Snapshot()
    {
        lock (_sync)
        {
            return new InboxConsumerStatus
            {
                Transport = _transport,
                ConsumerName = _consumerName,
                StartedAtUtc = _startedAtUtc,
                LastHeartbeatUtc = _lastHeartbeatUtc,
                LastReceivedUtc = _lastReceivedUtc,
                LastProcessedUtc = _lastProcessedUtc,
                LastDuplicateUtc = _lastDuplicateUtc,
                LastFailureUtc = _lastFailureUtc,
                LastDroppedInvalidUtc = _lastDroppedInvalidUtc,
                TotalReceived = _totalReceived,
                TotalProcessed = _totalProcessed,
                TotalDuplicates = _totalDuplicates,
                TotalFailures = _totalFailures,
                TotalDroppedInvalid = _totalDroppedInvalid,
                ConsecutiveFailures = _consecutiveFailures,
                LastErrorType = _lastErrorType,
            };
        }
    }

    private static string ValidateBounded(string value, string paramName, int maxLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (value.Length > maxLength || value.Any(char.IsControl))
            throw new ArgumentException($"Value must be at most {maxLength} non-control characters.", paramName);
        return value;
    }
}
