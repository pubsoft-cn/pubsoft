using Xunit;

namespace PubSoft.Caching.Conformance;

/// <summary>
/// Conformance suite for the <see cref="IDistributedLock"/> semantic contract. Inherit and implement
/// <see cref="TryCreateLock"/> to run every case against an implementation; cases covering optional
/// capabilities (fencing tokens, lease extension) skip themselves when the returned handle does not
/// implement <see cref="IFencedLockHandle"/>.
/// </summary>
/// <remarks>
/// The contract under test: mutual exclusion per key, acquisition failure reported as null after the
/// wait budget, release re-enabling acquisition, lease expiry auto-releasing for later waiters, and a
/// stale holder's release never deleting a newer owner's lease. Keys are unique per case, so cases
/// share backends safely without cleanup. Implementations may document stricter constraints (key
/// character or size limits); the suite only exercises the common ground every implementation must honor.
/// </remarks>
public abstract class DistributedLockConformance
{
    /// <summary>
    /// Creates the lock under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead — an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract IDistributedLock? TryCreateLock();

    /// <summary>Extra wait beyond lease expiry, giving the implementation's expiry granularity room.</summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(300);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Key() => $"conformance:{Guid.NewGuid():N}";

    private IDistributedLock RequireLock()
    {
        var mutex = TryCreateLock();
        Assert.SkipWhen(mutex is null, "The lock backend is not available in this environment.");
        return mutex!;
    }

    [Fact]
    public async Task HeldLock_BlocksSecondAcquisition_AndReleaseReenables()
    {
        var mutex = RequireLock();
        var key = Key();

        var first = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), cancellationToken: Cancellation);
        Assert.NotNull(first);

        var contended = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(100), Cancellation);
        Assert.Null(contended);

        await first.DisposeAsync();
        var reacquired = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2), Cancellation);
        Assert.NotNull(reacquired);
        await reacquired!.DisposeAsync();
    }

    [Fact]
    public async Task ZeroWait_IsNonBlockingTry()
    {
        var mutex = RequireLock();
        var key = Key();

        var held = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(held);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Assert.Null(await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation));
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"A zero-wait acquisition must fail fast; it took {elapsed}.");

        var other = await mutex.AcquireAsync(Key(), TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(other);
        await other!.DisposeAsync();
        await held.DisposeAsync();
    }

    [Fact]
    public async Task DifferentKeys_AreIndependent()
    {
        var mutex = RequireLock();

        var first = await mutex.AcquireAsync(Key(), TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        var second = await mutex.AcquireAsync(Key(), TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(first);
        Assert.NotNull(second);
        await first!.DisposeAsync();
        await second!.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentContention_ExactlyOneWins()
    {
        var mutex = RequireLock();
        var key = Key();

        var acquisitions = await Task.WhenAll(Enumerable.Range(0, 32).Select(async index =>
        {
            await Task.Yield();
            return await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        }));

        var winner = Assert.Single(acquisitions, handle => handle is not null);
        Assert.NotNull(winner);
        await winner!.DisposeAsync();
    }

    [Fact]
    public async Task LeaseExpiry_AllowsReacquisitionAfterLeaseLapses()
    {
        var mutex = RequireLock();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(300);

        var stale = await mutex.AcquireAsync(key, lease, cancellationToken: Cancellation);
        Assert.NotNull(stale);

        await Task.Delay(lease + ExpirationGrace, Cancellation);

        var waiter = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2), Cancellation);
        Assert.NotNull(waiter);
        await waiter!.DisposeAsync();
        await stale.DisposeAsync();
    }

    [Fact]
    public async Task StaleHolderRelease_DoesNotDeleteNewOwnersLease()
    {
        var mutex = RequireLock();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(300);

        var stale = await mutex.AcquireAsync(key, lease, cancellationToken: Cancellation);
        Assert.NotNull(stale);
        await Task.Delay(lease + ExpirationGrace, Cancellation);

        var newOwner = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(2), Cancellation);
        Assert.NotNull(newOwner);

        // The expired holder's release must be a no-op: ownership was already lost, so disposing
        // must not delete the lease the new owner is holding.
        await stale.DisposeAsync();
        Assert.Null(await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation));

        await newOwner!.DisposeAsync();
        var reacquired = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(reacquired);
        await reacquired!.DisposeAsync();
    }

    [Fact]
    public async Task DisposeTwice_IsBenign()
    {
        var mutex = RequireLock();
        var key = Key();

        var handle = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), cancellationToken: Cancellation);
        Assert.NotNull(handle);
        await handle.DisposeAsync();
        await handle.DisposeAsync();

        var reacquired = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(reacquired);
        await reacquired!.DisposeAsync();
    }

    [Fact]
    public async Task Validation_RejectsInvalidArguments()
    {
        var mutex = RequireLock();
        var key = Key();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(null!, TimeSpan.FromSeconds(1), cancellationToken: Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(string.Empty, TimeSpan.FromSeconds(1), cancellationToken: Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(key, TimeSpan.Zero, cancellationToken: Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(key, TimeSpan.FromMilliseconds(-1), cancellationToken: Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(key, TimeSpan.FromDays(8), cancellationToken: Cancellation));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => mutex.AcquireAsync(key, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(-2), Cancellation));
    }

    [Fact]
    public async Task CallerCancellation_AbandonsTheWait()
    {
        var mutex = RequireLock();
        var key = Key();

        var held = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), cancellationToken: Cancellation);
        Assert.NotNull(held);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5), cancelled.Token));

        // Abandoning the wait must not acquire anything: after the holder releases, the key is free.
        await held.DisposeAsync();
        var reacquired = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(reacquired);
        await reacquired!.DisposeAsync();
    }

    [Fact]
    public async Task FencingTokens_IncreaseAcrossSequentialAcquisitions()
    {
        var mutex = RequireLock();
        var key = Key();

        var tokens = new List<long>();
        for (var index = 0; index < 3; index++)
        {
            var handle = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), cancellationToken: Cancellation);
            Assert.NotNull(handle);
            Assert.SkipWhen(handle is not IFencedLockHandle, "The implementation does not expose fencing tokens.");
            tokens.Add(((IFencedLockHandle)handle).FencingToken);
            await handle.DisposeAsync();
        }

        Assert.Equal(tokens.Order().ToList(), tokens);
        Assert.Equal(tokens.Count, tokens.Distinct().Count());
    }

    [Fact]
    public async Task Extend_OwnedLeaseKeepsMutualExclusion()
    {
        var mutex = RequireLock();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(400);

        var handle = await mutex.AcquireAsync(key, lease, cancellationToken: Cancellation);
        Assert.NotNull(handle);
        Assert.SkipWhen(handle is not IFencedLockHandle, "The implementation does not expose lease extension.");
        var fenced = (IFencedLockHandle)handle;

        // Each extension lands well inside the current lease; after the second one the clock is
        // past the original expiry, so a contender succeeding here would prove extension is broken.
        await Task.Delay(lease / 2, Cancellation);
        Assert.True(await fenced.ExtendAsync(lease, Cancellation));
        await Task.Delay(lease / 2, Cancellation);
        Assert.True(await fenced.ExtendAsync(lease, Cancellation));

        Assert.Null(await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation));

        await handle.DisposeAsync();
        var reacquired = await mutex.AcquireAsync(key, TimeSpan.FromMinutes(1), TimeSpan.Zero, Cancellation);
        Assert.NotNull(reacquired);
        await reacquired!.DisposeAsync();
    }

    [Fact]
    public async Task Extend_AfterOwnershipLostReturnsFalse()
    {
        var mutex = RequireLock();
        var key = Key();
        var lease = TimeSpan.FromMilliseconds(300);

        var handle = await mutex.AcquireAsync(key, lease, cancellationToken: Cancellation);
        Assert.NotNull(handle);
        Assert.SkipWhen(handle is not IFencedLockHandle, "The implementation does not expose lease extension.");
        var fenced = (IFencedLockHandle)handle;

        await Task.Delay(lease + ExpirationGrace, Cancellation);
        Assert.False(await fenced.ExtendAsync(lease, Cancellation));

        await handle.DisposeAsync();
    }
}
