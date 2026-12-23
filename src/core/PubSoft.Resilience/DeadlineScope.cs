namespace PubSoft.Resilience;

/// <summary>
/// A timer-only deadline combined with the caller token into one downstream token, keeping
/// exact caller/deadline attribution for when a cancellation surfaces. A linked-cancel-after
/// source cannot tell its own timer apart from the caller, so attribution there is a race;
/// this type exists so call sites never rebuild the correct topology (or rebuild it wrong).
/// </summary>
/// <remarks>
/// Usage: pass <see cref="Token"/> downstream, then attribute in catch-filter order -
/// <c>when (scope.DeadlineFired)</c> first where deadline evidence must win (outbound health
/// accounting), caller cancellation second, and treat the remainder as stray cancellation.
/// Deadlines beyond the timer range (<c>CancelAfter</c> accepts at most 0xFFFFFFFE ms,
/// about 49.7 days) leave the timer unarmed: a deadline that far out is operationally no
/// deadline at all, and a large configured value must not crash the operation.
/// </remarks>
public sealed class DeadlineScope : IDisposable
{
    // CancelAfter accepts at most 0xFFFFFFFE ms (~49.7 days) and throws beyond that.
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(0xFFFFFFFE);

    private readonly CancellationTokenSource? _deadline;
    private readonly CancellationTokenSource? _combined;

    private DeadlineScope(CancellationTokenSource? deadline, CancellationTokenSource? combined, CancellationToken token)
    {
        _deadline = deadline;
        _combined = combined;
        Token = token;
    }

    /// <summary>The token to pass downstream - caller cancellation and deadline combined.</summary>
    public CancellationToken Token { get; }

    /// <summary>
    /// True when the deadline timer fired. Read it when the cancellation surfaces, in catch-filter
    /// order before the caller token wherever deadline evidence must win over correlated caller
    /// cancellation - caller timeouts closely matching configured budgets would otherwise
    /// reclassify genuine timeouts as caller abandonment and hide the outage.
    /// </summary>
    public bool DeadlineFired => _deadline?.IsCancellationRequested == true;

    /// <summary>
    /// Creates the scope. When <paramref name="timeout"/> is null or beyond the timer range the
    /// deadline never fires and <see cref="Token"/> is the caller token itself, unwrapped.
    /// </summary>
    public static DeadlineScope Create(TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (timeout is null || timeout.Value > MaxTimerDelay)
            return new DeadlineScope(null, null, cancellationToken);

        var deadline = new CancellationTokenSource();
        deadline.CancelAfter(timeout.Value);
        var combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        return new DeadlineScope(deadline, combined, combined.Token);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _combined?.Dispose();
        _deadline?.Dispose();
    }
}
