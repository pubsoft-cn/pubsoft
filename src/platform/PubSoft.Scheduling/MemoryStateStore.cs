using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace PubSoft.Scheduling;


/// <summary>In-process state store - last results + custom keys. Per-process; not shared across replicas.</summary>
public sealed class MemoryStateStore : IStateStore
{
    private const int MaxEntries = 4096;

    private static readonly TimeSpan s_lastResultLifetime = TimeSpan.FromDays(7);
    private readonly ConcurrentDictionary<string, StoredValue> _values = new(StringComparer.Ordinal);
    private readonly object _writesGate = new();
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly ILogger<MemoryStateStore>? _logger;

    /// <summary>Creates the store.</summary>
    public MemoryStateStore(TimeProvider? timeProvider = null, ILogger<MemoryStateStore>? logger = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<JobResult?> GetLastResultAsync(string jobName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        return GetAsync<JobResult>($"last:{jobName}", cancellationToken);
    }

    /// <inheritdoc />
    public Task UpdateStateAsync(string jobName, JobResult result, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobName);
        ArgumentNullException.ThrowIfNull(result);
        return SetAsync($"last:{jobName}", result, s_lastResultLifetime, cancellationToken);
    }

    /// <inheritdoc />
    public Task<T?> GetCustomStateAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return GetAsync<T>($"custom:{key}", cancellationToken);
    }

    /// <inheritdoc />
    public Task SetCustomStateAsync<T>(string key, T value, TimeSpan? expiry, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (expiry <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(expiry));
        return SetAsync($"custom:{key}", value, expiry, cancellationToken);
    }

    /// <inheritdoc />
    public Task RemoveCustomStateAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();
        _values.TryRemove($"custom:{key}", out _);
        return Task.CompletedTask;
    }

    private Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_values.TryGetValue(key, out var entry))
            return Task.FromResult<T?>(null);

        if (entry.ExpiresAt is { } expiresAt && expiresAt <= _timeProvider.GetUtcNow())
        {
            // Conditional removal: only delete when the expired entry is still the one we
            // observed - otherwise a concurrent fresh write would be removed here.
            ((ICollection<KeyValuePair<string, StoredValue>>)_values).Remove(new(key, entry));
            _logger?.LogDebug("Expired scheduler state entry removed.");
            return Task.FromResult<T?>(null);
        }

        return Task.FromResult(entry.Value as T);
    }

    private Task SetAsync<T>(string key, T value, TimeSpan? expiry, CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_writesGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset? expiresAt = expiry is { } lifetime ? _timeProvider.GetUtcNow() + lifetime : null;
            var keyExists = _values.TryGetValue(key, out _);
            if (!keyExists && _values.Count >= MaxEntries)
            {
                // Bounded: job/custom keys are caller-influenced - evict expired entries under
                // pressure and fail closed when still full rather than growing without limit.
                var now = _timeProvider.GetUtcNow();
                foreach (var pair in _values)
                {
                    if (pair.Value.ExpiresAt is { } expiryAt && expiryAt <= now)
                        ((ICollection<KeyValuePair<string, StoredValue>>)_values).Remove(pair);
                }
            }
            if (!keyExists && _values.Count >= MaxEntries)
                throw new InvalidOperationException(
                    $"MemoryStateStore capacity ({MaxEntries} entries) reached. The in-memory store is a development/test-grade primitive - use the EF Core state store for production workloads.");
            _values[key] = new StoredValue(value, expiresAt);
        }
        return Task.CompletedTask;
    }

    private sealed class StoredValue(object value, DateTimeOffset? expiresAt)
    {
        public object Value { get; } = value;
        public DateTimeOffset? ExpiresAt { get; } = expiresAt;
    }
}
