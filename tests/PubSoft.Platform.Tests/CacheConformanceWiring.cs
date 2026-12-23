using PubSoft.Caching;
using PubSoft.Caching.Conformance;
using PubSoft.Caching.Redis;
using StackExchange.Redis;

namespace PubSoft.Core.Tests;

/// <summary>Conformance wiring: the in-process cache honors both coordination capabilities.</summary>
public sealed class MemoryCacheConformanceTests : CacheConformance
{
    protected override bool SupportsSingleFlight => true;

    protected override bool SupportsInvalidationBarrier => true;

    protected override ICache? TryCreateCache() => new MemoryCache(cleanupInterval: TimeSpan.FromMinutes(1));
}

/// <summary>
/// Conformance wiring for the Redis cache. Single-flight and invalidation barriers are NOT
/// claimed: the implementation performs no cross-caller coordination, so concurrent misses each
/// run their factory and an in-flight factory writeback can resurrect a removed key. Both are
/// documented semantic constraints of the distributed implementation.
/// </summary>
public sealed class RedisCacheConformanceTests : CacheConformance
{
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(500);

    protected override ICache? TryCreateCache()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisCache(connection, new RedisCacheOptions
        {
            KeyPrefix = $"pubsoft:test:cacheconf:{Guid.NewGuid():N}:",
        });
    }
}
