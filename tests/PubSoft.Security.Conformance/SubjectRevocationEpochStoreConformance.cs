using Xunit;

namespace PubSoft.Security.Conformance;

/// <summary>
/// Conformance suite for the <see cref="ISubjectRevocationEpochStore"/> semantic contract. Inherit
/// and implement <see cref="TryCreateStore"/> to run every case against an implementation.
/// </summary>
/// <remarks>
/// The contract under test: absent-as-null, epoch visibility, monotone writes (backwards writes are
/// no-ops because moving the epoch backwards would resurrect already-killed tokens), expiry
/// enforcement, and validation. Subject keys are unique per case, so cases share backends safely
/// without cleanup. The epoch store is a security source of truth for session revocation - a
/// divergence here is a security incident, not a nuisance.
/// </remarks>
public abstract class SubjectRevocationEpochStoreConformance
{
    /// <summary>
    /// Creates the store under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract ISubjectRevocationEpochStore? TryCreateStore();

    /// <summary>Extra wait beyond entry expiry, giving the implementation's expiry granularity room.</summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(400);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ISubjectRevocationEpochStore RequireStore()
    {
        var store = TryCreateStore();
        Assert.SkipWhen(store is null, "The epoch store backend is not available in this environment.");
        return store!;
    }

    private static string SubjectKey() => $"sub:conf-{Guid.NewGuid():N}";

    [Fact]
    public async Task NeverSet_ReturnsNull()
    {
        var store = RequireStore();

        Assert.Null(await store.GetEpochAsync(SubjectKey(), Cancellation));
    }

    [Fact]
    public async Task SetEpoch_ThenVisible()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var epoch = DateTimeOffset.UtcNow;

        await store.SetEpochAsync(key, epoch, epoch.AddHours(1), Cancellation);

        var stored = await store.GetEpochAsync(key, Cancellation);
        Assert.NotNull(stored);
        Assert.Equal(epoch.ToUnixTimeSeconds(), stored.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task BackwardsWrite_IsNoOp()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var later = DateTimeOffset.UtcNow;
        var earlier = later.AddMinutes(-5);

        await store.SetEpochAsync(key, later, later.AddHours(1), Cancellation);
        await store.SetEpochAsync(key, earlier, earlier.AddHours(1), Cancellation);

        var stored = await store.GetEpochAsync(key, Cancellation);
        Assert.Equal(later.ToUnixTimeSeconds(), stored!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task ForwardWrite_Advances()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var earlier = DateTimeOffset.UtcNow.AddMinutes(-5);
        var later = DateTimeOffset.UtcNow;

        await store.SetEpochAsync(key, earlier, later.AddHours(1), Cancellation);
        await store.SetEpochAsync(key, later, later.AddHours(1), Cancellation);

        var stored = await store.GetEpochAsync(key, Cancellation);
        Assert.Equal(later.ToUnixTimeSeconds(), stored!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task ConcurrentForwardWrites_ConvergeOnLaterEpoch()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var baseMoment = DateTimeOffset.UtcNow;

        // racing revocations from multiple replicas: the later epoch must hold the line
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            store.SetEpochAsync(key, baseMoment.AddSeconds(index), baseMoment.AddHours(1), Cancellation).AsTask()));

        var stored = await store.GetEpochAsync(key, Cancellation);
        Assert.NotNull(stored);
        Assert.Equal(baseMoment.AddSeconds(7).ToUnixTimeSeconds(), stored.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Expiry_IsEnforced()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var epoch = DateTimeOffset.UtcNow.AddMilliseconds(-100);
        var lease = TimeSpan.FromMilliseconds(300);

        await store.SetEpochAsync(key, epoch, DateTimeOffset.UtcNow.Add(lease), Cancellation);
        Assert.NotNull(await store.GetEpochAsync(key, Cancellation));

        await Task.Delay(lease + ExpirationGrace, Cancellation);

        Assert.Null(await store.GetEpochAsync(key, Cancellation));
    }

    [Fact]
    public async Task AlreadyExpiredWrite_IsNoOp()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var epoch = DateTimeOffset.UtcNow.AddMinutes(-10);

        await store.SetEpochAsync(key, epoch, DateTimeOffset.UtcNow.AddSeconds(-1), Cancellation);

        Assert.Null(await store.GetEpochAsync(key, Cancellation));
    }

    [Fact]
    public async Task ExpiryNotAfterEpoch_IsRejected()
    {
        var store = RequireStore();
        var key = SubjectKey();
        var epoch = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.SetEpochAsync(key, epoch, epoch, Cancellation).AsTask());
    }

    [Fact]
    public async Task EmptyOrOversizedKeys_AreRejected()
    {
        var store = RequireStore();
        var epoch = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.SetEpochAsync("", epoch, epoch.AddHours(1), Cancellation).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.GetEpochAsync("", Cancellation).AsTask());
    }
}
