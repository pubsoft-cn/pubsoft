using Xunit;

namespace PubSoft.Security.Conformance;

/// <summary>
/// Conformance suite for the <see cref="INonceStore"/> semantic contract. Inherit and implement
/// <see cref="TryCreateStore"/> to run every case against an implementation.
/// </summary>
/// <remarks>
/// The contract under test: first-use reservation, atomic exactly-one-winner under concurrency,
/// replay rejection, scope isolation, already-expired nonces never reserving, and validation.
/// Scope/nonce pairs are unique per case, so cases share backends safely without cleanup.
/// Whether a nonce may be re-reserved after its expiry passes is deliberately NOT pinned -
/// entries live only until expiry in every implementation, and correct callers never re-present
/// a nonce whose signed timestamp has already become unacceptable.
/// </remarks>
public abstract class NonceStoreConformance
{
    /// <summary>
    /// Creates the store under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract INonceStore? TryCreateStore();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private INonceStore RequireStore()
    {
        var store = TryCreateStore();
        Assert.SkipWhen(store is null, "The nonce-store backend is not available in this environment.");
        return store!;
    }

    private static DateTimeOffset Expiry() => DateTimeOffset.UtcNow.AddMinutes(5);

    [Fact]
    public async Task FirstUse_Succeeds()
    {
        var store = RequireStore();

        Assert.True(await store.TryUseAsync("conf", Guid.NewGuid().ToString("N"), Expiry(), Cancellation));
    }

    [Fact]
    public async Task Replay_SameScopeSameNonceFails()
    {
        var store = RequireStore();
        var nonce = Guid.NewGuid().ToString("N");

        Assert.True(await store.TryUseAsync("conf", nonce, Expiry(), Cancellation));
        Assert.False(await store.TryUseAsync("conf", nonce, Expiry(), Cancellation));
    }

    [Fact]
    public async Task DifferentScopes_SameNonceAreIndependent()
    {
        var store = RequireStore();
        var nonce = Guid.NewGuid().ToString("N");

        Assert.True(await store.TryUseAsync("conf-a", nonce, Expiry(), Cancellation));
        Assert.True(await store.TryUseAsync("conf-b", nonce, Expiry(), Cancellation));
    }

    [Fact]
    public async Task ConcurrentUse_ExactlyOneWins()
    {
        var store = RequireStore();
        var nonce = Guid.NewGuid().ToString("N");

        // The reservation must be atomic: without it, concurrent replays of the same signed
        // request would all pass - the exact replay-attack window the store exists to close.
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 32).Select(async _ =>
        {
            await Task.Yield();
            return await store.TryUseAsync("conf", nonce, Expiry(), Cancellation).AsTask();
        }));

        Assert.Equal(1, outcomes.Count(static won => won));
    }

    [Fact]
    public async Task AlreadyExpiredNonce_NeverReserves()
    {
        var store = RequireStore();
        var nonce = Guid.NewGuid().ToString("N");

        Assert.False(await store.TryUseAsync("conf", nonce, DateTimeOffset.UtcNow.AddSeconds(-1), Cancellation));

        // The failed attempt must not leave a reservation behind: the same nonce presented with
        // a live expiry still reserves.
        Assert.True(await store.TryUseAsync("conf", nonce, Expiry(), Cancellation));
    }

    [Fact]
    public async Task Validation_RejectsNullOrWhitespace()
    {
        var store = RequireStore();
        var nonce = Guid.NewGuid().ToString("N");

        foreach (var bad in new[] { null!, "", "   " })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.TryUseAsync(bad, nonce, Expiry(), Cancellation).AsTask());
            await Assert.ThrowsAnyAsync<ArgumentException>(() => store.TryUseAsync("conf", bad, Expiry(), Cancellation).AsTask());
        }
    }

    [Fact]
    public async Task UnicodeScopeAndNonce_Roundtrip()
    {
        var store = RequireStore();
        var nonce = "随机🔑" + Guid.NewGuid().ToString("N");

        Assert.True(await store.TryUseAsync("作用域", nonce, Expiry(), Cancellation));
        Assert.False(await store.TryUseAsync("作用域", nonce, Expiry(), Cancellation));
    }
}
