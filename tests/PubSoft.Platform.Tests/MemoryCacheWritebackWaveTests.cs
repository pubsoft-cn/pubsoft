using System.Reflection;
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

    [Fact]
    public async Task SaturatedCoordinationRunsWithoutCoalescingOrWriteback()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(5));
        var gates = Enumerable.Range(0, 512)
            .Select(_ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var pending = gates.Select((gate, index) => cache.GetOrSetAsync<string>(
                $"held:{index}", () => gate.Task, cancellationToken: TestContext.Current.CancellationToken))
            .ToArray();
        try
        {
            var overflow = await cache.GetOrSetAsync(
                "overflow", () => Task.FromResult("computed"), cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal("computed", overflow);
            Assert.Null(await cache.GetAsync<string>("overflow", TestContext.Current.CancellationToken));
        }
        finally
        {
            foreach (var gate in gates)
                gate.TrySetResult("done");
            await Task.WhenAll(pending);
        }
    }

    [Fact]
    public async Task MissingKeyCardinalityLeavesNoWritebackMetadataBehind()
    {
        using var cache = new MemoryCache(TimeSpan.FromHours(1));
        for (var index = 0; index < 2_000; index++)
            await cache.RemoveAsync("missing:" + index, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(
            typeof(MemoryCache).GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            field => field.Name.Contains("generation", StringComparison.OrdinalIgnoreCase));
        var registrations = typeof(MemoryCache)
            .GetField("_factoryRegistrations", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(cache)!;
        Assert.Equal(0, (int)registrations.GetType().GetProperty("Count")!.GetValue(registrations)!);
    }
}
