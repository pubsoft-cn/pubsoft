using PubSoft.Caching;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Wave-A4 regression: in-flight factory writebacks must not overwrite explicit updates or
/// backfill behind invalidation barriers (audit: cache consistency boundary).
/// </summary>
public sealed class MemoryCacheWritebackWaveTests
{
    [Fact]
    public async Task ExplicitSetDuringFlightIsNotOverwrittenByStaleWriteback()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var factoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = cache.GetOrSetAsync<string>("k", () => factoryGate.Task);

        await Task.Delay(50);
        await cache.SetAsync("k", "fresh");
        factoryGate.SetResult("stale");
        await read;

        Assert.Equal("fresh", await cache.GetAsync<string>("k"));
    }

    [Fact]
    public async Task RemoveOfUnpopulatedKeyDuringFlightBarsWriteback()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var factoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = cache.GetOrSetAsync<string>("k", () => factoryGate.Task);

        await Task.Delay(50);
        await cache.RemoveAsync("k");
        factoryGate.SetResult("stale");
        await read;

        Assert.Null(await cache.GetAsync<string>("k"));
    }

    [Fact]
    public async Task UntouchedWritebackStillPopulates()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var value = await cache.GetOrSetAsync("k", () => Task.FromResult("computed"));
        Assert.Equal("computed", value);
        Assert.Equal("computed", await cache.GetAsync<string>("k"));
    }

    [Fact]
    public async Task JoinerSharesFactoryStartBaseline()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var factoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetOrSetAsync<string>("k", () => factoryGate.Task);
        await Task.Delay(30);
        var second = cache.GetOrSetAsync<string>("k", () => Task.FromResult("other"));
        await Task.Delay(30);
        await cache.SetAsync("k", "fresh");
        factoryGate.SetResult("stale");
        await Task.WhenAll(first, second);

        Assert.Equal("fresh", await cache.GetAsync<string>("k"));
    }
}
