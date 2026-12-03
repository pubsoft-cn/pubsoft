using PubSoft.Caching;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class CachingTests
{
    [Fact]
    public async Task SetAndGet_RoundTripsValues()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));

        await cache.SetAsync("user:1", "Ada", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("Ada", await cache.GetAsync<string>("user:1", TestContext.Current.CancellationToken));
        Assert.True(await cache.ExistsAsync("user:1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExpiredValues_AreNotVisible()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));
        await cache.SetAsync("short", "value", TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        await Task.Delay(60, TestContext.Current.CancellationToken);

        Assert.Null(await cache.GetAsync<string>("short", TestContext.Current.CancellationToken));
        Assert.False(await cache.ExistsAsync("short", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoveByPattern_UsesEscapedGlobSemantics()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));
        await cache.SetManyAsync(new Dictionary<string, string>
        {
            ["user.1"] = "one",
            ["user.12"] = "twelve",
            ["userX1"] = "other",
        }, cancellationToken: TestContext.Current.CancellationToken);

        await cache.RemoveByPatternAsync("user.?", TestContext.Current.CancellationToken);

        Assert.False(await cache.ExistsAsync("user.1", TestContext.Current.CancellationToken));
        Assert.True(await cache.ExistsAsync("user.12", TestContext.Current.CancellationToken));
        Assert.True(await cache.ExistsAsync("userX1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoveByPattern_RejectsOversizedPatterns()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.RemoveByPatternAsync(new string('*', 513), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cache_EnforcesConfiguredCapacity()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1), maxSize: 3);
        await cache.SetManyAsync(Enumerable.Range(0, 20)
            .Select(index => new KeyValuePair<string, string>($"item:{index}", index.ToString())), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(cache.GetStatistics().TotalEntries <= 3);
    }

    [Fact]
    public async Task GetOrSet_CoalescesConcurrentFactoriesPerKey()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));
        var factoryCalls = 0;

        var requests = Enumerable.Range(0, 32)
            .Select(_ => cache.GetOrSetAsync("shared", async () =>
            {
                Interlocked.Increment(ref factoryCalls);
                await Task.Delay(30);
                return "value";
            }));

        var values = await Task.WhenAll(requests);

        Assert.All(values, value => Assert.Equal("value", value));
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task GetOrSet_CancelledWaiterDetachesWithoutKillingSharedFactory()
    {
        // Audit: callers waiting on an in-flight factory did not observe their cancellation
        // token. Cancellation detaches the waiter only - the shared factory keeps running for
        // other joiners and its registration survives until the factory completes.
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryCalls = 0;
        Task<string> Factory()
        {
            Interlocked.Increment(ref factoryCalls);
            return release.Task.ContinueWith(_ => "value", TaskScheduler.Default)!;
        }

        using var cts = new CancellationTokenSource();
        var cancelledWaiter = cache.GetOrSetAsync("shared", Factory, cancellationToken: cts.Token);
        var joiner = cache.GetOrSetAsync(
            "shared", Factory, cancellationToken: TestContext.Current.CancellationToken);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);
        Assert.False(joiner.IsCompleted, "cancelling one waiter must not fault the shared factory");

        release.SetResult();
        Assert.Equal("value", await joiner);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task GetOrSet_FaultedFactoryReleasesRegistrationForRetry()
    {
        using var cache = new MemoryCache(TimeSpan.FromMinutes(1));
        var factoryCalls = 0;
        Task<string> Factory()
        {
            var call = Interlocked.Increment(ref factoryCalls);
            return call == 1
                ? Task.FromException<string>(new InvalidOperationException("first attempt failed"))
                : Task.FromResult("value");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => cache.GetOrSetAsync(
                "shared", Factory, cancellationToken: TestContext.Current.CancellationToken));

        // The faulted registration must be released promptly - the next call starts a fresh
        // factory instead of awaiting the failed task again.
        Assert.Equal("value", await cache.GetOrSetAsync(
            "shared", Factory, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(2, factoryCalls);
    }

    [Fact]
    public void Cache_RejectsInvalidCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryCache(maxSize: 0));
    }
}
