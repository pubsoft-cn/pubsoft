namespace PubSoft.Security;


/// <summary>
/// Bounded in-process subject revocation epoch store. Single-instance deployments only -
/// multi-instance deployments register a shared implementation (e.g. Redis) behind the same
/// contract, or revocation events never reach sibling validators.
/// </summary>
/// <param name="maxEntries">Hard cap on retained entries; 1-1_000_000.</param>
/// <param name="timeProvider">Clock; UTC real time when null.</param>
public sealed class MemorySubjectRevocationEpochStore(int maxEntries = 100_000, TimeProvider? timeProvider = null)
    : ISubjectRevocationEpochStore
{
    private const int MaxSubjectKeyLength = 256;
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(5);

    private readonly int _maxEntries = maxEntries is >= 1 and <= 1_000_000
        ? maxEntries
        : throw new ArgumentOutOfRangeException(nameof(maxEntries), "maxEntries must be within 1-1_000_000.");
    private readonly Dictionary<string, (DateTimeOffset Epoch, DateTimeOffset ExpiresAt)> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _sweepBuffer = new();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private DateTimeOffset _lastSweepUtc = DateTimeOffset.MinValue;

    /// <inheritdoc />
    public ValueTask SetEpochAsync(
        string subjectKey,
        DateTimeOffset epoch,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        if (expiresAt <= epoch)
            throw new ArgumentException("expiresAt must be later than the epoch, or the marker dies before the tokens it revokes.", nameof(expiresAt));

        var now = _timeProvider.GetUtcNow();
        if (expiresAt <= now)
            return ValueTask.CompletedTask;

        lock (_entries)
        {
            if (now - _lastSweepUtc >= SweepInterval)
            {
                SweepExpired(now);
                _lastSweepUtc = now;
            }

            if (_entries.TryGetValue(subjectKey, out var existing))
            {
                // monotone: never move the epoch backwards - that would resurrect already-killed tokens
                if (existing.Epoch >= epoch)
                    return ValueTask.CompletedTask;
            }
            else if (_entries.Count >= _maxEntries)
            {
                SweepExpired(now);
                if (_entries.Count >= _maxEntries)
                    throw new InvalidOperationException($"MemorySubjectRevocationEpochStore is at capacity ({_maxEntries}).");
            }

            _entries[subjectKey] = (epoch, expiresAt);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<DateTimeOffset?> GetEpochAsync(string subjectKey, CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        var now = _timeProvider.GetUtcNow();
        lock (_entries)
        {
            if (!_entries.TryGetValue(subjectKey, out var entry))
                return ValueTask.FromResult<DateTimeOffset?>(null);
            if (entry.ExpiresAt <= now)
            {
                _entries.Remove(subjectKey);
                return ValueTask.FromResult<DateTimeOffset?>(null);
            }

            return ValueTask.FromResult<DateTimeOffset?>(entry.Epoch);
        }
    }

    private void SweepExpired(DateTimeOffset now)
    {
        _sweepBuffer.Clear();
        foreach (var pair in _entries)
            if (pair.Value.ExpiresAt <= now)
                _sweepBuffer.Add(pair.Key);
        foreach (var key in _sweepBuffer)
            _entries.Remove(key);
    }

    private static void CheckKey(string subjectKey)
    {
        if (string.IsNullOrEmpty(subjectKey) || subjectKey.Length > MaxSubjectKeyLength)
            throw new ArgumentException("Subject keys must be non-empty and at most 256 characters.", nameof(subjectKey));
    }
}
