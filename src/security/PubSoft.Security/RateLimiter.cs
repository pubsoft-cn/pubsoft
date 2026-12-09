using System.Collections.Concurrent;

namespace PubSoft.Security;


/// <summary>A bounded, process-local sliding-window limiter with atomic per-identifier accounting.</summary>
/// <remarks>
/// The limiter uses the standard weighted sliding-window approximation:
/// <c>previous * (1 - elapsed/window) + current</c>. A request is admitted only when that request
/// still fits inside the configured weighted quota, so fixed-window boundary bursts are not accepted.
/// This limiter is not distributed and must not be used as a cluster-wide quota.
/// </remarks>
public sealed class RateLimiter
{
    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly object _capacityGate = new();
    private readonly RateLimiterOptions _options;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    /// <summary>Creates a limiter; <paramref name="timeProvider"/> is injectable for tests.</summary>
    public RateLimiter(RateLimiterOptions? options = null, TimeProvider? timeProvider = null)
    {
        options ??= new RateLimiterOptions();
        ValidateOptions(options);
        _options = new RateLimiterOptions
        {
            RequestsPerWindow = options.RequestsPerWindow,
            WindowSize = options.WindowSize,
            Enabled = options.Enabled,
            LimitByIpAddress = options.LimitByIpAddress,
            LimitByUserId = options.LimitByUserId,
            MaxIdentifiers = options.MaxIdentifiers
        };
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Counts one request against <paramref name="identifier"/> and reports the limit outcome.</summary>
    public RateLimitResult CheckRateLimit(string? identifier)
        => CheckRateLimit(identifier, countRequest: true);

    /// <summary>Checks the limit; pass <paramref name="countRequest"/> = false to probe without consuming a slot.</summary>
    public RateLimitResult CheckRateLimit(string? identifier, bool countRequest)
    {
        var now = _timeProvider.GetUtcNow();
        if (!_options.Enabled)
            return Allowed(int.MaxValue, AddWindowClamped(now));
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 256)
            return Denied("invalid_identifier", now);

        identifier = identifier.Trim();
        while (true)
        {
            now = _timeProvider.GetUtcNow();
            if (!_windows.TryGetValue(identifier, out var window))
            {
                if (!countRequest)
                    return Allowed(_options.RequestsPerWindow, AddWindowClamped(now));

                lock (_capacityGate)
                {
                    CleanupExpiredEntries(now);
                    if (!_windows.TryGetValue(identifier, out window))
                    {
                        if (_windows.Count >= _options.MaxIdentifiers)
                            return Denied("identifier_capacity_exceeded", now);

                        window = new Window(now.UtcTicks);
                        _windows.TryAdd(identifier, window);
                    }
                }
            }

            lock (window.Gate)
            {
                if (!_windows.TryGetValue(identifier, out var canonical) || !ReferenceEquals(canonical, window))
                    continue;

                RollForward(window, now, _options.WindowSize.Ticks);
                var elapsedTicks = Math.Clamp(now.UtcTicks - window.StartedAtTicks, 0, _options.WindowSize.Ticks);

                // Scale the weighted count by windowTicks. Comparing in tick units keeps the admission
                // decision exact without changing the standard approximation:
                // previous * (1 - elapsed/window) + current.
                var weightedTicks =
                    window.PreviousCount * (decimal)(_options.WindowSize.Ticks - elapsedTicks)
                    + window.Count * (decimal)_options.WindowSize.Ticks;
                var limitTicks = (decimal)_options.RequestsPerWindow * _options.WindowSize.Ticks;
                var resetAt = GetWindowEnd(window.StartedAtTicks);
                if (weightedTicks + _options.WindowSize.Ticks > limitTicks)
                {
                    return new RateLimitResult
                    {
                        IsAllowed = false,
                        RemainingRequests = 0,
                        ResetTime = GetEarliestAdmissionTime(window, _options.WindowSize.Ticks).UtcDateTime,
                        RejectionReason = "rate_limit_exceeded"
                    };
                }

                if (countRequest)
                {
                    window.Count++;
                    weightedTicks += _options.WindowSize.Ticks;
                }

                var remaining = (int)Math.Floor((limitTicks - weightedTicks) / _options.WindowSize.Ticks);
                return Allowed(remaining, resetAt);
            }
        }
    }

    /// <summary>Checks the IP bucket when <c>LimitByIpAddress</c> is enabled; always allowed otherwise.</summary>
    public RateLimitResult CheckByIpAddress(string? ipAddress)
        => _options.LimitByIpAddress ? CheckRateLimit(ipAddress) : Allowed(int.MaxValue, AddWindowClamped(_timeProvider.GetUtcNow()));

    /// <summary>Checks the user bucket when <c>LimitByUserId</c> is enabled; always allowed otherwise.</summary>
    public RateLimitResult CheckByUserId(long userId)
        => _options.LimitByUserId ? CheckRateLimit(userId.ToString(System.Globalization.CultureInfo.InvariantCulture)) : Allowed(int.MaxValue, AddWindowClamped(_timeProvider.GetUtcNow()));

    /// <summary>Drops the bucket for <paramref name="identifier"/>, clearing its weighted sliding-window usage.</summary>
    public void ResetRateLimit(string? identifier)
    {
        if (!string.IsNullOrWhiteSpace(identifier)
            && _windows.TryGetValue(identifier.Trim(), out var window))
        {
            lock (window.Gate)
                _windows.TryRemove(new KeyValuePair<string, Window>(identifier.Trim(), window));
        }
    }

    /// <summary>Removes windows that have fully expired.</summary>
    public void CleanupExpiredEntries()
        => CleanupExpiredEntries(_timeProvider.GetUtcNow());

    /// <summary>Snapshot of tracked identifiers and request counts.</summary>
    public RateLimitStats GetStats()
    {
        var now = _timeProvider.GetUtcNow();
        var activeCount = 0;
        long totalRequests = 0;
        foreach (var window in _windows.Values)
        {
            lock (window.Gate)
            {
                var effectiveCount = EffectiveCount(window, now, _options.WindowSize.Ticks);
                if (effectiveCount > 0)
                {
                    activeCount++;
                    totalRequests = Math.Min(int.MaxValue, totalRequests + effectiveCount);
                }
            }
        }

        return new RateLimitStats
        {
            TotalIdentifiers = _windows.Count,
            ActiveIdentifiers = activeCount,
            TotalRequests = (int)totalRequests
        };
    }

    private void CleanupExpiredEntries(DateTimeOffset now)
    {
        foreach (var pair in _windows)
        {
            lock (pair.Value.Gate)
            {
                var elapsedTicks = now.UtcTicks - pair.Value.StartedAtTicks;
                if (elapsedTicks >= 0 && elapsedTicks / _options.WindowSize.Ticks >= 2)
                    _windows.TryRemove(new KeyValuePair<string, Window>(pair.Key, pair.Value));
            }
        }
    }

    private static void RollForward(Window window, DateTimeOffset now, long windowTicks)
    {
        var elapsedTicks = now.UtcTicks - window.StartedAtTicks;
        if (elapsedTicks < windowTicks)
            return;

        var elapsedWindows = elapsedTicks / windowTicks;
        window.PreviousCount = elapsedWindows == 1 ? window.Count : 0;
        window.Count = 0;
        window.StartedAtTicks += elapsedWindows * windowTicks;
    }

    private static int EffectiveCount(Window window, DateTimeOffset now, long windowTicks)
    {
        var elapsedTicks = now.UtcTicks - window.StartedAtTicks;
        if (elapsedTicks < 0)
            return window.PreviousCount + window.Count;

        var elapsedWindows = elapsedTicks / windowTicks;
        if (elapsedWindows == 0)
            return window.PreviousCount + window.Count;
        return elapsedWindows == 1 ? window.Count : 0;
    }

    private DateTimeOffset AddWindowClamped(DateTimeOffset now)
        => _options.WindowSize.Ticks > DateTime.MaxValue.Ticks - now.UtcTicks
            ? DateTimeOffset.MaxValue
            : new DateTimeOffset(now.UtcTicks + _options.WindowSize.Ticks, TimeSpan.Zero);

    private DateTimeOffset GetWindowEnd(long startedAtTicks)
        => _options.WindowSize.Ticks > DateTime.MaxValue.Ticks - startedAtTicks
            ? DateTimeOffset.MaxValue
            : new DateTimeOffset(startedAtTicks + _options.WindowSize.Ticks, TimeSpan.Zero);

    // Earliest admission under the decaying weight, in tick-scaled units per frame:
    // W(e) = previous*(window-e) + current*window, admissible when W(e) + window <= limit*window.
    // When the current frame cannot decay enough (the in-frame count alone overfills the quota),
    // rollover moves Count into the previous slot and the second frame decays the rest -- two
    // frames always suffice because weight approaches zero continuously.
    private DateTimeOffset GetEarliestAdmissionTime(Window window, long windowTicks)
    {
        var inCurrentFrame = SolveDecayOffset(window.PreviousCount, window.Count, _options.RequestsPerWindow, windowTicks);
        var frameOffset = inCurrentFrame
            ?? windowTicks + SolveDecayOffset(window.Count, 0, _options.RequestsPerWindow, windowTicks)!.Value;
        return frameOffset > DateTime.MaxValue.Ticks - window.StartedAtTicks
            ? DateTimeOffset.MaxValue
            : new DateTimeOffset(window.StartedAtTicks + frameOffset, TimeSpan.Zero);
    }

    private static long? SolveDecayOffset(int previousCount, int currentCount, int limit, long windowTicks)
    {
        var rhs = (decimal)(limit - currentCount - 1) * windowTicks;
        if (rhs < 0)
            return null;
        if (previousCount == 0)
            return 0;
        var solution = windowTicks - rhs / previousCount;
        if (solution > windowTicks)
            return null;
        return solution <= 0 ? 0 : (long)Math.Ceiling(solution);
    }

    private static void ValidateOptions(RateLimiterOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.RequestsPerWindow);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.WindowSize, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxIdentifiers);
    }

    private static RateLimitResult Allowed(int remaining, DateTimeOffset resetAt)
        => new() { IsAllowed = true, RemainingRequests = remaining, ResetTime = resetAt.UtcDateTime };

    private static RateLimitResult Denied(string reason, DateTimeOffset now)
        => new() { IsAllowed = false, RemainingRequests = 0, ResetTime = now.UtcDateTime, RejectionReason = reason };

    private sealed class Window(long startedAtTicks)
    {
        public object Gate { get; } = new();
        public long StartedAtTicks { get; set; } = startedAtTicks;
        public int PreviousCount { get; set; }
        public int Count { get; set; }
    }

    /// <summary>Point-in-time limiter counters.</summary>
    public sealed class RateLimitStats
    {
        /// <summary>Identifiers ever seen.</summary>
        public int TotalIdentifiers { get; init; }
        /// <summary>Identifiers with usage still influencing the sliding-window approximation.</summary>
        public int ActiveIdentifiers { get; init; }
        /// <summary>Raw requests counted in non-expired frames; this is diagnostic volume, not weighted quota usage.</summary>
        public int TotalRequests { get; init; }
    }
}
