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
        var read = cache.GetOrSetAsync<string>("k", () => factoryGate.Task, cancellationToken: TestContext.Current.CancellationToken);

        await Task.Delay(50, TestContext.Current.CancellationToken);
        await cache.SetAsync("k", "fresh", cancellationToken: TestContext.Current.CancellationToken);
        factoryGate.SetResult("stale");
        await read;

        Assert.Equal("fresh", await cache.GetAsync<string>("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoveOfUnpopulatedKeyDuringFlightBarsWriteback()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var factoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = cache.GetOrSetAsync<string>("k", () => factoryGate.Task, cancellationToken: TestContext.Current.CancellationToken);

        await Task.Delay(50, TestContext.Current.CancellationToken);
        await cache.RemoveAsync("k", TestContext.Current.CancellationToken);
        factoryGate.SetResult("stale");
        await read;

        Assert.Null(await cache.GetAsync<string>("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UntouchedWritebackStillPopulates()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var value = await cache.GetOrSetAsync("k", () => Task.FromResult("computed"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("computed", value);
        Assert.Equal("computed", await cache.GetAsync<string>("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task JoinerSharesFactoryStartBaseline()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var factoryGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetOrSetAsync<string>("k", () => factoryGate.Task, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        var second = cache.GetOrSetAsync<string>("k", () => Task.FromResult("other"), cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        await cache.SetAsync("k", "fresh", cancellationToken: TestContext.Current.CancellationToken);
        factoryGate.SetResult("stale");
        await Task.WhenAll(first, second);

        Assert.Equal("fresh", await cache.GetAsync<string>("k", TestContext.Current.CancellationToken));
    }
}
