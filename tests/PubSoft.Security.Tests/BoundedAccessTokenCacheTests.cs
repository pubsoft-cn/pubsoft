using PubSoft.Authentication.OAuthProviders;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class BoundedAccessTokenCacheTests
{
    [Fact]
    public void FullCacheSkipsNewValidKeysAndStillReplacesTrackedKeys()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var cache = new BoundedAccessTokenCache(2);
        cache.Set("a", "token-a", now.AddMinutes(10), now);
        cache.Set("b", "token-b", now.AddMinutes(10), now);

        cache.Set("c", "token-c", now.AddMinutes(10), now);
        cache.Set("a", "token-a2", now.AddMinutes(10), now);

        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet("a", now, out var token));
        Assert.Equal("token-a2", token);
        Assert.False(cache.TryGet("c", now, out _));
    }

    [Fact]
    public void ExpiredEntriesAreReclaimedBeforeCapacityIsEnforced()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var cache = new BoundedAccessTokenCache(2);
        cache.Set("expired", "old", now.AddMinutes(-1), now.AddMinutes(-2));
        cache.Set("valid", "token", now.AddMinutes(10), now);

        cache.Set("new", "token-new", now.AddMinutes(10), now);

        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet("new", now, out _));
    }

    [Fact]
    public async Task ConcurrentWritesCannotExceedCapacity()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var cache = new BoundedAccessTokenCache(8);

        await Task.WhenAll(Enumerable.Range(0, 256).Select(index => Task.Run(() =>
            cache.Set("key:" + index, "token", now.AddMinutes(10), now))));

        Assert.True(cache.Count <= 8);
    }
}
