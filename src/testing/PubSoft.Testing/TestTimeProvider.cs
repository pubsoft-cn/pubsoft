namespace PubSoft.Testing;


/// <summary>
/// Manually controlled <see cref="TimeProvider"/> for deterministic tests. UTC now and timers
/// advance only when the test moves the clock; local time zone and timestamp frequency fall
/// through to the system provider.
/// </summary>
public sealed class TestTimeProvider : TimeProvider
{
    private const uint MaxSupportedTimeoutMilliseconds = 0xfffffffe;

    private readonly object _sync = new();
    private readonly HashSet<Waiter> _waiters = [];
    private DateTimeOffset _utcNow;
    private volatile int _wakeWaitersGate;

    /// <summary>Creates the provider at a fixed instant.</summary>
    public TestTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
            return _utcNow;
    }

    /// <summary>Moves the clock to a fixed instant and fires any timers due by that instant.</summary>
    public void SetUtcNow(DateTimeOffset utcNow)
    {
        lock (_sync)
        {
            if (utcNow < _utcNow)
                throw new ArgumentOutOfRangeException(nameof(utcNow), "Cannot move the test clock backwards.");
            _utcNow = utcNow;
        }
        WakeWaiters();
    }

    /// <summary>Advances the clock and fires any timers due within the elapsed interval.</summary>
    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delta));
        lock (_sync)
            _utcNow += delta;
        WakeWaiters();
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new TestTimer(this, callback, state);
        _ = timer.Change(dueTime, period);
        return timer;
    }

    private static long ValidateMilliseconds(TimeSpan value, string parameterName)
    {
        var milliseconds = (long)value.TotalMilliseconds;
        if (milliseconds < -1 || milliseconds > MaxSupportedTimeoutMilliseconds)
            throw new ArgumentOutOfRangeException(parameterName);
        return milliseconds;
    }

    private void AddWaiter(Waiter waiter, TimeSpan dueTime)
    {
        lock (_sync)
        {
            waiter.ScheduledOn = _utcNow.Ticks;
            waiter.WakeupTime = _utcNow.Ticks + dueTime.Ticks;
            _ = _waiters.Add(waiter);
        }
        WakeWaiters();
    }

    private void RemoveWaiter(Waiter waiter)
    {
        lock (_sync)
            _ = _waiters.Remove(waiter);
    }

    private void WakeWaiters()
    {
        if (Interlocked.CompareExchange(ref _wakeWaitersGate, 1, 0) == 1)
            return;

        try
        {
            while (true)
            {
                Waiter? candidate = null;
                long nowTicks;
                lock (_sync)
                {
                    nowTicks = _utcNow.Ticks;
                    foreach (var waiter in _waiters)
                    {
                        if (waiter.WakeupTime > nowTicks)
                            continue;
                        if (candidate is null
                            || waiter.WakeupTime < candidate.WakeupTime
                            || waiter.WakeupTime == candidate.WakeupTime && waiter.ScheduledOn < candidate.ScheduledOn)
                            candidate = waiter;
                    }

                    if (candidate is null)
                        break;
                }

                long oldTicks;
                lock (_sync)
                    oldTicks = _utcNow.Ticks;
                candidate.InvokeCallback();
                lock (_sync)
                    nowTicks = _utcNow.Ticks;

                if (candidate.PeriodTicks > 0)
                {
                    candidate.ScheduledOn = nowTicks;
                    candidate.WakeupTime = oldTicks == nowTicks
                        ? candidate.WakeupTime + candidate.PeriodTicks
                        : nowTicks + candidate.PeriodTicks;
                }
                else
                {
                    RemoveWaiter(candidate);
                }
            }
        }
        finally
        {
            _wakeWaitersGate = 0;
        }

        if (HasDueWaiter())
            WakeWaiters();
    }

    private bool HasDueWaiter()
    {
        lock (_sync)
        {
            var nowTicks = _utcNow.Ticks;
            foreach (var waiter in _waiters)
                if (waiter.WakeupTime <= nowTicks)
                    return true;
            return false;
        }
    }

    private sealed class Waiter(TimerCallback callback, object? state, long periodTicks)
    {
        public long ScheduledOn { get; set; } = -1;
        public long WakeupTime { get; set; } = -1;
        public long PeriodTicks { get; } = periodTicks;

        public void InvokeCallback() => callback(state);
    }

    private sealed class TestTimer(TestTimeProvider timeProvider, TimerCallback callback, object? state) : ITimer
    {
        private Waiter? _waiter;
        private TestTimeProvider? _timeProvider = timeProvider;
        private TimerCallback? _callback = callback;
        private object? _state = state;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var dueTimeMilliseconds = ValidateMilliseconds(dueTime, nameof(dueTime));
            var periodMilliseconds = ValidateMilliseconds(period, nameof(period));
            var provider = _timeProvider;
            if (provider is null)
                return false;

            if (_waiter is not null)
            {
                provider.RemoveWaiter(_waiter);
                _waiter = null;
            }
            if (dueTimeMilliseconds < 0)
                return true;

            var periodTicks = periodMilliseconds < 0 ? 0 : period.Ticks;
            _waiter = new Waiter(_callback!, _state, periodTicks);
            provider.AddWaiter(_waiter, dueTime);
            return true;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        private void Dispose(bool _)
        {
            if (_waiter is not null)
            {
                _timeProvider?.RemoveWaiter(_waiter);
                _waiter = null;
            }
            _timeProvider = null;
            _callback = null;
            _state = null;
        }

        ~TestTimer() => Dispose(false);
    }
}
