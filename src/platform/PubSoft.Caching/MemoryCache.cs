using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace PubSoft.Caching;

/// <summary>In-process <see cref="ICache"/> with size cap and expiry sweep.</summary>
public sealed class MemoryCache : ICache, IDisposable
{
    private const int MaxCachedPatterns = 256;
    private const int MaxInFlightFactories = 512;

    /// <summary>Per-entry cap -- 4M chars for strings / 4 MiB for binaries, so a single entry cannot exhaust memory.</summary>
    private const int MaxValueChars = 4_194_304;
    private const int MaxValueBytes = 4_194_304;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, FactoryRegistration> _factoryRegistrations = new(StringComparer.Ordinal);
    private readonly Timer _cleanupTimer;
    private readonly int _maxSize;
    private readonly object _lock = new();
    private readonly object _regexCacheLock = new();
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly ConcurrentDictionary<string, Regex> _regexCache = new(StringComparer.Ordinal);
    // Per-key mutation generations coordinate in-flight factory writebacks: explicit host
    // mutations (set/remove/pattern-remove) increment the key's generation, and a factory
    // result is written back only if no mutation committed since the factory started. Entries
    // for keys without in-flight factories are reaped by the cleanup sweep. Expiry and LRU
    // eviction intentionally do NOT increment - they are not invalidation barriers.
    private readonly ConcurrentDictionary<string, long> _generations = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Creates the cache.</summary>
    public MemoryCache(TimeSpan? cleanupInterval = null, int maxSize = 10000, TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        var interval = cleanupInterval ?? TimeSpan.FromMinutes(5);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cleanupInterval), "Cleanup interval must be positive.");
        if (maxSize < 1)
            throw new ArgumentOutOfRangeException(nameof(maxSize), "Maximum cache size must be at least one.");

        _maxSize = maxSize;
        _cleanupTimer = new Timer(CleanupExpiredEntries, null, interval, interval);
    }

    /// <inheritdoc />
    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        if (_cache.TryGetValue(key, out var entry) && !entry.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
        {
            entry.LastAccessTime = _timeProvider.GetUtcNow().UtcDateTime;
            return Task.FromResult(entry.Value as T);
        }
        return Task.FromResult<T?>(null);
    }

    /// <inheritdoc />
    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        ValidateValue(value);
        ValidateExpiry(expiry);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        lock (_lock)
        {
            ThrowIfDisposed();
            if (!_cache.ContainsKey(key) && _cache.Count >= _maxSize) // pubsoft:exempt PUBSOFT012 "ContainsKey guards eviction only - set always writes"
                EvictLRUEntries();
            _cache[key] = new CacheEntry(value, now, expiry.HasValue ? now.Add(expiry.Value) : null, now);
            _generations.AddOrUpdate(key, 1L, (_, generation) => generation + 1);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        lock (_lock)
        {
            _cache.TryRemove(key, out _);
            // Increment even when the key was absent: removing a not-yet-populated key is an
            // invalidation barrier and must invalidate in-flight factory writebacks.
            _generations.AddOrUpdate(key, 1L, (_, generation) => generation + 1);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateKey(key);
        return Task.FromResult(_cache.TryGetValue(key, out var entry) && !entry.IsExpired(_timeProvider.GetUtcNow().UtcDateTime));
    }

    /// <inheritdoc />
    public async Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        ValidateKey(key);
        ValidateExpiry(expiry);
        var cachedValue = await GetAsync<T>(key, cancellationToken).ConfigureAwait(false);
        if (cachedValue is not null) return cachedValue;

        cancellationToken.ThrowIfCancellationRequested();
        // Single-flight is bounded and remains an optimization, not a semantic. Under
        // saturation, run this factory without registering it rather than growing the table.
        FactoryRegistration? registration = null;
        bool runWithoutCoordination;
        long directSnapshot = 0;
        lock (_lock)
        {
            ThrowIfDisposed();
            runWithoutCoordination = _factoryRegistrations.Count >= MaxInFlightFactories;
            if (runWithoutCoordination)
                directSnapshot = _generations.GetOrAdd(key, 0L);
            else
                registration = _factoryRegistrations.GetOrAdd(key, _ => new FactoryRegistration(
                    async () => await factory().ConfigureAwait(false),
                    this,
                    key));
        }
        if (runWithoutCoordination)
        {
            var directValue = (T?)await factory().WaitAsync(cancellationToken).ConfigureAwait(false);
            if (directValue is not null)
                WriteBackIfUntouched(key, directValue, expiry, directSnapshot);
            return directValue!;
        }
        var factoryTask = registration!.InFlight;
        // Registration lives as long as the factory task, not the caller: a cancelled waiter
        // must not deregister a still-running factory (new callers would then spawn a second
        // factory for the same key), and a completed/faulted factory must always release the
        // table slot. Removal is a key+value pair match, so duplicate continuations are safe.
        _ = factoryTask.Value.ContinueWith( // pubsoft:exempt PUBSOFT062 "cleanup continuation: pair-removal cannot throw; ordering irrelevant"
            static (_, state) =>
            {
                var (table, k, reg) =
                    ((ConcurrentDictionary<string, FactoryRegistration> Table, string Key, FactoryRegistration Reg))state!;
                ((ICollection<KeyValuePair<string, FactoryRegistration>>)table)
                    .Remove(new KeyValuePair<string, FactoryRegistration>(k, reg));
            },
            (_factoryRegistrations, key, registration),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var value = (T?)await factoryTask.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (value is not null)
            WriteBackIfUntouched(key, value, expiry, registration.GenerationSnapshot);
        return value!;
    }

    /// <inheritdoc />
    public Task<Dictionary<string, T?>> GetManyAsync<T>(IEnumerable<string> keys, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Dictionary<string, T?>(StringComparer.Ordinal);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var key in keys)
        {
            ValidateKey(key);
            if (_cache.TryGetValue(key, out var entry) && !entry.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
            {
                entry.LastAccessTime = now;
                result[key] = entry.Value as T;
            }
            else
            {
                result[key] = null;
            }
        }
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task SetManyAsync<T>(IEnumerable<KeyValuePair<string, T>> items, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateExpiry(expiry);
        var materialized = items.ToArray();
        foreach (var item in materialized)
        {
            ValidateKey(item.Key);
            ValidateValue(item.Value);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        DateTime? expiryTime = expiry.HasValue ? now.Add(expiry.Value) : null;
        lock (_lock)
        {
            ThrowIfDisposed();
            foreach (var item in materialized)
            {
                if (!_cache.ContainsKey(item.Key) && _cache.Count >= _maxSize) // pubsoft:exempt PUBSOFT012 "ContainsKey guards eviction only - set always writes"
                    EvictLRUEntries();
                _cache[item.Key] = new CacheEntry(item.Value, now, expiryTime, now);
                _generations.AddOrUpdate(item.Key, 1L, (_, generation) => generation + 1);
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        var materialized = keys.ToArray();
        foreach (var key in materialized)
            ValidateKey(key);
        lock (_lock)
        {
            foreach (var key in materialized)
            {
                _cache.TryRemove(key, out _);
                _generations.AddOrUpdate(key, 1L, (_, generation) => generation + 1);
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePattern(pattern);
        // Bounded: callers can enumerate unbounded distinct patterns - cache up to the cap
        // and build uncached beyond it; correctness never depends on a cache hit.
        var regex = _regexCache.TryGetValue(pattern, out var cachedRegex)
            ? cachedRegex
            : BuildAndCachePatternRegex(pattern);
        lock (_lock)
        {
            foreach (var key in _cache.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (regex.IsMatch(key) && _cache.TryRemove(key, out _))
                    _generations.AddOrUpdate(key, 1L, (_, generation) => generation + 1);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Returns entry/expiry counters.</summary>
    public CacheStatistics GetStatistics()
    {
        lock (_lock)
        {
            return new CacheStatistics
            {
                TotalEntries = _cache.Count,
                ExpiredEntries = _cache.Values.Count(entry => entry.IsExpired(_timeProvider.GetUtcNow().UtcDateTime)),
                SizeLimit = _maxSize,
            };
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _cleanupTimer.Dispose();
            _cache.Clear();
            lock (_regexCacheLock)
                _regexCache.Clear();
        }
    }

    private void CleanupExpiredEntries(object? state)
    {
        lock (_lock)
        {
            if (_disposed) return;
            foreach (var pair in _cache)
            {
                if (pair.Value.IsExpired(_timeProvider.GetUtcNow().UtcDateTime))
                    _cache.TryRemove(pair.Key, out _);
            }
            // Generation entries only matter while a factory is in flight for the key; without
            // this sweep they would accumulate with the cardinality of mutated keys.
            foreach (var key in _generations.Keys)
            {
                if (!_factoryRegistrations.ContainsKey(key))
                    _generations.TryRemove(key, out _);
            }
        }
    }

    private void EvictLRUEntries()
    {
        var evictCount = Math.Max(1, _maxSize / 10);
        var comparer = Comparer<EvictionCandidate>.Create((left, right) =>
        {
            var comparison = left.LastAccessTime.CompareTo(right.LastAccessTime);
            return comparison != 0 ? comparison : StringComparer.Ordinal.Compare(left.Key, right.Key);
        });
        var heap = new SortedSet<EvictionCandidate>(comparer);
        foreach (var pair in _cache)
        {
            var candidate = new EvictionCandidate(pair.Key, pair.Value, pair.Value.LastAccessTime);
            if (heap.Count < evictCount)
                heap.Add(candidate);
            else if (comparer.Compare(candidate, heap.Max!) < 0)
            {
                heap.Remove(heap.Max!);
                heap.Add(candidate);
            }
        }
        foreach (var candidate in heap)
            ((ICollection<KeyValuePair<string, CacheEntry>>)_cache)
                .Remove(new KeyValuePair<string, CacheEntry>(candidate.Key, candidate.Entry));
    }

    // Writes the factory result only when no explicit mutation committed for the key since the
    // snapshot - otherwise the writeback could overwrite a newer value or backfill behind an
    // invalidation barrier. A skipped writeback only costs one extra factory invocation on the
    // next read; a wrong writeback serves stale data.
    private void WriteBackIfUntouched<T>(string key, T value, TimeSpan? expiry, long generationSnapshot) where T : class
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        lock (_lock)
        {
            if (_disposed) return;
            if (!_generations.TryGetValue(key, out var current) || current != generationSnapshot)
                return;
            if (!_cache.ContainsKey(key) && _cache.Count >= _maxSize) // pubsoft:exempt PUBSOFT012 "ContainsKey guards eviction only - writeback always writes when untouched"
                EvictLRUEntries();
            _cache[key] = new CacheEntry(value, now, expiry.HasValue ? now.Add(expiry.Value) : null, now);
        }
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Cache key must not be empty.", nameof(key));
        if (key.Length > 512)
            throw new ArgumentException("Cache key must not exceed 512 characters.", nameof(key));
    }

    private static void ValidateValue<T>(T value) where T : class
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        // 内存缓存同样限值上限--string/byte[] 可直接度量；其余托管对象由 _maxSize 条目数封顶兜底
        switch (value)
        {
            case string s when s.Length > MaxValueChars:
                throw new ArgumentOutOfRangeException(nameof(value), $"String cache value exceeds {MaxValueChars} characters.");
            case byte[] b when b.Length > MaxValueBytes:
                throw new ArgumentOutOfRangeException(nameof(value), $"Binary cache value exceeds {MaxValueBytes} bytes.");
        }
    }

    private static void ValidatePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            throw new ArgumentException("Pattern must not be empty.", nameof(pattern));
        if (pattern.Length > 512)
            throw new ArgumentException("Pattern must not exceed 512 characters.", nameof(pattern));
    }

    private static void ValidateExpiry(TimeSpan? expiry)
    {
        if (expiry <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(expiry), "Expiry must be positive when specified.");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private Regex BuildAndCachePatternRegex(string pattern)
    {
        if (_regexCache.TryGetValue(pattern, out var cachedRegex))
            return cachedRegex;

        var regex = BuildPatternRegex(pattern);
        lock (_regexCacheLock)
        {
            if (_regexCache.TryGetValue(pattern, out cachedRegex))
                return cachedRegex;
            if (_regexCache.Count < MaxCachedPatterns)
                _regexCache.TryAdd(pattern, regex);
        }
        return regex;
    }

    private static Regex BuildPatternRegex(string value)
    {
        var builder = new StringBuilder("^");
        foreach (var character in value)
        {
            builder.Append(character switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(character.ToString()),
            });
        }
        builder.Append('$');
        return new Regex(builder.ToString(), RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    /// <summary>Cache counters.</summary>
    public sealed class CacheStatistics
    {
        /// <summary>Entries currently stored.</summary>
        public int TotalEntries { get; init; }
        /// <summary>Stored-but-expired entries.</summary>
        public int ExpiredEntries { get; init; }
        /// <summary>Configured size cap.</summary>
        public int SizeLimit { get; init; }
    }

    // Captures the mutation generation exactly when the factory computation starts, so callers
    // joining an already-running factory share the correct invalidation baseline rather than
    // their own later registration time.
    private sealed class FactoryRegistration
    {
        public FactoryRegistration(Func<Task<object?>> factory, MemoryCache owner, string key)
        {
            InFlight = new Lazy<Task<object?>>(
                async () =>
                {
                    lock (owner._lock)
                        GenerationSnapshot = owner._generations.GetOrAdd(key, 0L);
                    return await factory().ConfigureAwait(false);
                },
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public Lazy<Task<object?>> InFlight { get; }
        public long GenerationSnapshot { get; private set; } = -1;
    }

    private sealed record EvictionCandidate(string Key, CacheEntry Entry, DateTime LastAccessTime);

    private sealed class CacheEntry(object value, DateTime createdTime, DateTime? expiryTime, DateTime lastAccessTime)
    {
        private long _lastAccessUtcTicks = lastAccessTime.Ticks;

        public object Value { get; } = value;
        public DateTime CreatedTime { get; } = createdTime;
        public DateTime? ExpiryTime { get; } = expiryTime;
        public DateTime LastAccessTime
        {
            get => new(Interlocked.Read(ref _lastAccessUtcTicks), DateTimeKind.Utc);
            set => Interlocked.Exchange(ref _lastAccessUtcTicks, value.Ticks);
        }
        public bool IsExpired(DateTime now) => ExpiryTime.HasValue && now >= ExpiryTime.Value;
    }
}
