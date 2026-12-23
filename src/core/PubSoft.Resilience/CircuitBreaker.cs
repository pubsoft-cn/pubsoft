using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace PubSoft.Resilience;

/// <summary>Per-host circuit breaker: opens after a failure streak, half-opens for a probe after the cool-down.</summary>
public sealed class CircuitBreaker
{
    private const int MaxTrackedHosts = 1024;


    private readonly ConcurrentDictionary<string, CircuitState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _statesGate = new();
    private readonly ILogger<CircuitBreaker>? _logger;
    private readonly TimeProvider _timeProvider = TimeProvider.System;


    /// <summary>Creates a breaker; <paramref name="timeProvider"/> is injectable for tests.</summary>
    public CircuitBreaker(ILogger<CircuitBreaker>? logger = null, TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Trip thresholds and cool-down.</summary>
    public CircuitBreakerOptions Options { get; set; } = new();

    /// <summary>
    /// Whether a call to <paramref name="host"/> may proceed - false while open, when no half-open probe is
    /// available, or when the host cannot be tracked because the state limit is full.
    /// For concurrent asynchronous calls, prefer <see cref="TryAcquireLease"/> so completions are associated
    /// with the specific acquisition.
    /// </summary>
    public bool TryAcquire(string host)
        => TryAcquireLease(host) is not null;

    /// <summary>
    /// Acquires an ownership-aware permit for a call, or returns null while the circuit is open, another
    /// half-open probe is in flight, or the host cannot be tracked because the state limit is full.
    /// </summary>
    public CircuitBreakerLease? TryAcquireLease(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var state = ResolveState(host);
        if (state is null)
            return null;
        lock (state.Sync)
        {
            if (state.Status == State.Closed)
                return new CircuitBreakerLease(this, host, state, state.Generation, isHalfOpenProbe: false);
            if (state.Status == State.Open)
            {
                if (_timeProvider.GetUtcNow() < state.OpenUntil)
                    return null;
                state.Status = State.HalfOpen;
                state.HalfOpenProbeInFlight = true;
                state.Generation++;
                _logger?.LogInformation("Circuit breaker for {Host} transitioned to HalfOpen", host);
                return new CircuitBreakerLease(this, host, state, state.Generation, isHalfOpenProbe: true);
            }

            if (state.HalfOpenProbeInFlight)
                return null;
            state.HalfOpenProbeInFlight = true;
            return new CircuitBreakerLease(this, host, state, state.Generation, isHalfOpenProbe: true);
        }
    }

    /// <summary>
    /// Records a host-level success for compatibility with manually managed calls.
    /// For concurrent asynchronous calls, use the lease overload to prevent stale completions from changing state.
    /// </summary>
    public void RecordSuccess(string host)
    {
        if (!_states.TryGetValue(host, out var state)) return;
        lock (state.Sync)
        {
            var now = _timeProvider.GetUtcNow();
            RecordRollingSample(state, now, failure: false);
            state.FailureCount = 0;
            var wasHalfOpen = state.Status == State.HalfOpen;
            state.HalfOpenProbeInFlight = false;
            if (wasHalfOpen)
            {
                state.Status = State.Closed;
                state.Generation++;
                _logger?.LogInformation("Circuit breaker for {Host} transitioned to Closed", host);
            }
        }
    }

    /// <summary>Marks an acquired call as successful, unless its permit became stale after a state transition.</summary>
    public void RecordSuccess(CircuitBreakerLease lease)
    {
        var (state, generation) = CompleteLease(lease);
        lock (state.Sync)
        {
            if (state.Generation != generation)
                return;
            if (lease.IsHalfOpenProbe)
            {
                if (state.Status != State.HalfOpen || !state.HalfOpenProbeInFlight)
                    return;

                RecordRollingSample(state, _timeProvider.GetUtcNow(), failure: false);
                state.FailureCount = 0;
                state.HalfOpenProbeInFlight = false;
                state.Status = State.Closed;
                state.Generation++;
                _logger?.LogInformation("Circuit breaker for {Host} transitioned to Closed", lease.Host);
                return;
            }

            if (state.Status != State.Closed)
                return;
            RecordRollingSample(state, _timeProvider.GetUtcNow(), failure: false);
            state.FailureCount = 0;
        }
    }

    /// <summary>
    /// Records a host-level failure for compatibility with manually managed calls.
    /// For concurrent asynchronous calls, use the lease overload to associate the outcome with its acquisition.
    /// </summary>
    public void RecordFailure(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var state = ResolveState(host);
        if (state is null)
            return;
        lock (state.Sync)
        {
            RecordFailureLocked(host, state);
        }
    }

    /// <summary>Marks an acquired call as failed, unless its permit became stale after a state transition.</summary>
    public void RecordFailure(CircuitBreakerLease lease)
    {
        var (state, generation) = CompleteLease(lease);
        lock (state.Sync)
        {
            if (state.Generation != generation)
                return;
            if ((lease.IsHalfOpenProbe && state.Status != State.HalfOpen)
                || (!lease.IsHalfOpenProbe && state.Status != State.Closed))
                return;
            RecordFailureLocked(lease.Host, state);
        }
    }

    /// <summary>
    /// Releases an in-flight half-open probe for <paramref name="host"/> without changing circuit health.
    /// For concurrent asynchronous calls, use the lease overload to release only the probe owned by that call.
    /// </summary>
    public void Abandon(string host)
    {
        if (!_states.TryGetValue(host, out var state)) return;
        lock (state.Sync)
        {
            if (state.Status == State.HalfOpen && state.HalfOpenProbeInFlight)
            {
                state.HalfOpenProbeInFlight = false;
                state.Generation++;
            }
        }
    }

    /// <summary>
    /// Releases an acquired permit without changing circuit health. No effect when the lease was
    /// already completed by an earlier record or abandon call, so a finally-style cleanup can
    /// abandon unconditionally after any outcome.
    /// </summary>
    public void Abandon(CircuitBreakerLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!lease.TryComplete(this) || !lease.IsHalfOpenProbe)
            return;
        if (lease.State is not CircuitState state)
            throw new InvalidOperationException("The circuit breaker lease state is invalid.");
        lock (state.Sync)
        {
            if (state.Generation == lease.Generation && state.Status == State.HalfOpen)
            {
                state.HalfOpenProbeInFlight = false;
                state.Generation++;
            }
        }
    }

    /// <summary>
    /// Current circuit state for a host; returns <see cref="State.Unavailable"/> when a new host cannot be tracked
    /// because the state limit is full.
    /// </summary>
    public State GetState(string host)
    {
        if (!_states.TryGetValue(host, out var state))
            return _states.Count >= MaxTrackedHosts ? State.Unavailable : State.Closed;
        lock (state.Sync) return state.Status;
    }
    private bool ShouldOpen(CircuitState state, DateTimeOffset now)
    {
        if (Options.Mode == CircuitBreakerMode.ConsecutiveFailures)
            return state.FailureCount >= Options.FailureThreshold;
        if (Options.FailureRatio <= 0 || Options.FailureRatio > 1
            || Options.MinimumThroughput <= 0 || Options.SamplingDuration <= TimeSpan.Zero)
            return false;

        var bucketTicks = RollingBucketTicks(Options.SamplingDuration);
        var currentBucket = now.UtcTicks / bucketTicks;
        var oldestBucket = currentBucket - CircuitState.RollingBucketCount + 1;
        var total = 0;
        var failures = 0;
        foreach (var bucket in state.RollingBuckets)
        {
            if (bucket.Index < oldestBucket || bucket.Index > currentBucket)
                continue;
            total += bucket.Total;
            failures += bucket.Failures;
        }
        return total >= Options.MinimumThroughput && failures / (double)total >= Options.FailureRatio;
    }

    private void RecordRollingSample(CircuitState state, DateTimeOffset now, bool failure)
    {
        if (Options.Mode != CircuitBreakerMode.RollingFailureRatio || Options.SamplingDuration <= TimeSpan.Zero)
            return;
        var bucketTicks = RollingBucketTicks(Options.SamplingDuration);
        var bucketIndex = now.UtcTicks / bucketTicks;
        var slot = (int)(((bucketIndex % CircuitState.RollingBucketCount) + CircuitState.RollingBucketCount) % CircuitState.RollingBucketCount);
        if (state.RollingBuckets[slot].Index != bucketIndex)
            state.RollingBuckets[slot] = new RollingBucket { Index = bucketIndex };
        state.RollingBuckets[slot].Total++;
        if (failure)
            state.RollingBuckets[slot].Failures++;
    }

    private void RecordFailureLocked(string host, CircuitState state)
    {
        var now = _timeProvider.GetUtcNow();
        RecordRollingSample(state, now, failure: true);
        state.FailureCount++;
        state.HalfOpenProbeInFlight = false;
        if (state.Status == State.HalfOpen || ShouldOpen(state, now))
        {
            state.Status = State.Open;
            state.OpenUntil = now.Add(Options.OpenTimeout);
            state.Generation++;
            _logger?.LogWarning("Circuit breaker for {Host} opened after {Count} failures until {Until}",
                host, state.FailureCount, state.OpenUntil);
        }
    }

    private (CircuitState State, long Generation) CompleteLease(CircuitBreakerLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.Complete(this);
        if (lease.State is not CircuitState state)
            throw new InvalidOperationException("The circuit breaker lease state is invalid.");
        return (state, lease.Generation);
    }

    private static long RollingBucketTicks(TimeSpan samplingDuration)
        => Math.Max(1, samplingDuration.Ticks / CircuitState.RollingBucketCount);


    // Bounded: upstream callers can reach unbounded distinct hosts - track circuit state up to
    // the cap. Hosts already tracked keep full protection; new hosts fail closed at capacity.
    private CircuitState? ResolveState(string host)
    {
        if (_states.TryGetValue(host, out var existing))
            return existing;
        lock (_statesGate)
        {
            if (_states.TryGetValue(host, out existing))
                return existing;
            if (_states.Count >= MaxTrackedHosts)
                return null;
            var created = new CircuitState();
            _states.TryAdd(host, created);
            return created;
        }
    }

    /// <summary>Circuit state.</summary>
    public enum State
    {
        /// <summary>Calls flow normally.</summary>
        Closed,
        /// <summary>Calls are rejected fast.</summary>
        Open,
        /// <summary>One probe call is allowed.</summary>
        HalfOpen,
        /// <summary>A new host cannot be tracked because the state limit is full.</summary>
        Unavailable
    }

    private struct RollingBucket
    {
        public long Index { get; set; }
        public int Total { get; set; }
        public int Failures { get; set; }
    }


    private sealed class CircuitState
    {
        public const int RollingBucketCount = 30;
        public object Sync { get; } = new();
        public State Status { get; set; }
        public int FailureCount { get; set; }
        public DateTimeOffset OpenUntil { get; set; }
        public bool HalfOpenProbeInFlight { get; set; }
        public long Generation { get; set; }
        public RollingBucket[] RollingBuckets { get; } = new RollingBucket[RollingBucketCount];
    }
}

/// <summary>Opaque ownership token for one circuit-breaker acquisition.</summary>
public sealed class CircuitBreakerLease
{
    private int _completed;

    internal CircuitBreakerLease(
        CircuitBreaker owner,
        string host,
        object state,
        long generation,
        bool isHalfOpenProbe)
    {
        Owner = owner;
        Host = host;
        State = state;
        Generation = generation;
        IsHalfOpenProbe = isHalfOpenProbe;
    }

    internal CircuitBreaker Owner { get; }
    internal string Host { get; }
    internal object State { get; }
    internal long Generation { get; }
    internal bool IsHalfOpenProbe { get; }

    internal void Complete(CircuitBreaker owner)
    {
        ValidateOwner(owner);
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            throw new InvalidOperationException("The circuit-breaker lease has already been completed.");
    }

    internal bool TryComplete(CircuitBreaker owner)
    {
        ValidateOwner(owner);
        return Interlocked.Exchange(ref _completed, 1) == 0;
    }

    private void ValidateOwner(CircuitBreaker owner)
    {
        if (!ReferenceEquals(Owner, owner))
            throw new ArgumentException("The lease belongs to a different circuit breaker.", nameof(owner));
    }
}

/// <summary>Circuit-breaker thresholds.</summary>
public sealed class CircuitBreakerOptions
{
    /// <summary>Failure measurement strategy.</summary>
    public CircuitBreakerMode Mode { get; set; } = CircuitBreakerMode.ConsecutiveFailures;
    /// <summary>Consecutive failures that open the circuit in <see cref="CircuitBreakerMode.ConsecutiveFailures"/> mode.</summary>
    public int FailureThreshold { get; set; } = 5;
    /// <summary>Failure ratio that opens the circuit in rolling-ratio mode; must be in (0, 1].</summary>
    public double FailureRatio { get; set; } = 0.5;
    /// <summary>Minimum rolling-window calls required before the ratio can open the circuit.</summary>
    public int MinimumThroughput { get; set; } = 10;
    /// <summary>Rolling observation window for ratio mode.</summary>
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>How long the circuit stays open before allowing a probe.</summary>
    public TimeSpan OpenTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Circuit-breaker failure measurement strategy.</summary>
public enum CircuitBreakerMode
{
    /// <summary>Open after a consecutive failure streak.</summary>
    ConsecutiveFailures,
    /// <summary>Open when failures reach a ratio over a rolling time window and minimum throughput.</summary>
    RollingFailureRatio

}
