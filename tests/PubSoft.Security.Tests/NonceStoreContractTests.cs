using PubSoft.Testing;
using Xunit;

namespace PubSoft.Security.Tests;

public sealed class NonceStoreContractTests
{
    [Fact]
    public async Task MemoryStore_ConcurrentReservationsResolveToSingleWinner()
    {
        var store = new MemoryNonceStore();
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);

        var results = await Task.WhenAll(Enumerable.Range(0, 64)
            .Select(_ => store.TryUseAsync("contract", "shared-nonce", expiresAt).AsTask()));

        Assert.Single(results, accepted => accepted);
        Assert.Equal(63, results.Count(accepted => !accepted));
    }

    [Fact]
    public async Task MemoryStore_ScopesAreIndependentAndExpiredNonceCanBeReservedAgain()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new TestTimeProvider(now);
        var store = new MemoryNonceStore(timeProvider: time);

        Assert.True(await store.TryUseAsync("first", "nonce", now.AddSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(await store.TryUseAsync("second", "nonce", now.AddSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(await store.TryUseAsync("first", "nonce", now.AddSeconds(10), TestContext.Current.CancellationToken));

        time.Advance(TimeSpan.FromSeconds(11));
        Assert.True(await store.TryUseAsync("first", "nonce", now.AddSeconds(20), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MemoryStore_CapacityFailsClosedAfterExpiredSweep()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new TestTimeProvider(now);
        var store = new MemoryNonceStore(maxEntries: 1, timeProvider: time);
        Assert.True(await store.TryUseAsync("contract", "live", now.AddMinutes(5), TestContext.Current.CancellationToken));

        Assert.False(await store.TryUseAsync("contract", "other", now.AddMinutes(5), TestContext.Current.CancellationToken));

        time.Advance(TimeSpan.FromMinutes(6));
        Assert.True(await store.TryUseAsync("contract", "other", time.GetUtcNow().AddMinutes(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MemoryStore_RejectsAlreadyExpiredNonce()
    {
        var store = new MemoryNonceStore();

        Assert.False(await store.TryUseAsync("contract", "expired", DateTimeOffset.UtcNow.AddSeconds(-1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MemoryStore_CadenceSweepReclaimsExpiredEntries()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = new TestTimeProvider(now);
        var store = new MemoryNonceStore(timeProvider: time);

        for (var i = 0; i < 3; i++)
            Assert.True(await store.TryUseAsync("scope", $"nonce-{i}", now.AddMinutes(1), TestContext.Current.CancellationToken));
        Assert.Equal(3, CountEntries(store));

        time.Advance(TimeSpan.FromMinutes(6)); // entries expired AND sweep cadence due

        Assert.True(await store.TryUseAsync("scope", "nonce-new", now.AddMinutes(7), TestContext.Current.CancellationToken));
        Assert.Equal(1, CountEntries(store)); // expired residue reclaimed by the write-cadence sweep, not just at capacity
    }

    private static int CountEntries(MemoryNonceStore store)
        => ((System.Collections.IDictionary)typeof(MemoryNonceStore)
            .GetField("_entries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(store)!).Count;
}
