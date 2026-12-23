using PubSoft.Caching;
using PubSoft.Caching.Conformance;
using PubSoft.Caching.Redis;
using StackExchange.Redis;

namespace PubSoft.Core.Tests;

/// <summary>
/// Runs the shared <see cref="DistributedLockConformance"/> suite against the single-process lock.
/// Always available - fencing and extension cases skip themselves because the in-process handle
/// honestly does not implement <see cref="IFencedLockHandle"/>.
/// </summary>
public sealed class InProcessDistributedLockConformanceTests : DistributedLockConformance
{
    protected override IDistributedLock? TryCreateLock() => new InProcessDistributedLock();
}

/// <summary>
/// Runs the shared <see cref="DistributedLockConformance"/> suite against the Redis lock over the
/// shared test multiplexer. Skips when PUBSOFT_REDIS is not set; a configured-but-unreachable
/// server fails the cases instead of skipping them.
/// </summary>
public sealed class RedisDistributedLockConformanceTests : DistributedLockConformance
{
    // One multiplexer for the whole test run: xunit creates a fresh class instance per case,
    // and per-case multiplexers would leak connections until process exit either way.
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(500);

    protected override IDistributedLock? TryCreateLock()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisDistributedLock(connection, new RedisDistributedLockOptions
        {
            KeyPrefix = $"pubsoft:test:conformance:{Guid.NewGuid():N}:",
        });
    }
}
