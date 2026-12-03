using System.Reflection;
using PubSoft.Caching;
using PubSoft.Caching.Redis;
using StackExchange.Redis;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class RedisDistributedLockTests
{
    [Fact]
    public async Task LockSnapshotsOptionsAndRejectsSubMillisecondLeaseWithoutRedisAccess()
    {
        var connection = DispatchProxy.Create<IConnectionMultiplexer, UnusedRedisProxy>();
        var options = new RedisDistributedLockOptions { KeyPrefix = "safe:" };
        var distributedLock = new RedisDistributedLock(connection, options);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            distributedLock.AcquireAsync("item", TimeSpan.FromTicks(1), cancellationToken: TestContext.Current.CancellationToken));

        options.KeyPrefix = "invalid{";
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            distributedLock.AcquireAsync("item", TimeSpan.FromSeconds(1), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("Redis should not be reached in this test.", exception.Message);
    }

    private sealed class LockFixture : IAsyncDisposable
    {
        private LockFixture(IConnectionMultiplexer connection, string prefix, string configuration)
        {
            Connection = connection;
            Prefix = prefix;
            Configuration = configuration;
        }

        public IConnectionMultiplexer Connection { get; }
        public string Prefix { get; }
        public string Configuration { get; }

        public static async Task<LockFixture> ConnectAsync()
        {
            var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS")
                ?? throw new InvalidOperationException("Redis tests are enabled without PUBSOFT_REDIS.");
            var connection = await ConnectionMultiplexer.ConnectAsync(configuration);
            return new LockFixture(connection, $"pubsoft:test:{Guid.NewGuid():N}:", configuration);
        }

        public async ValueTask DisposeAsync()
        {
            // 集群模式逐节点 SCAN+DEL——KEYS+unpack 在 cluster 下不可用（跨 slot 报错）
            var db = Connection.GetDatabase();
            foreach (var endpoint in Connection.GetEndPoints())
            {
                var server = Connection.GetServer(endpoint);
                var keys = server.KeysAsync(pattern: Prefix + "*");
                var batch = db.CreateBatch();
                var tasks = new List<Task>();
                await foreach (var key in keys)
                    tasks.Add(batch.KeyDeleteAsync(key));
                batch.Execute();
                await Task.WhenAll(tasks);
            }
            await Connection.CloseAsync();
            Connection.Dispose();
        }
    }

    [RedisFact]
    public async Task Acquire_MutuallyExcludesAcrossIndependentConnections()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        using var secondConnection = await ConnectionMultiplexer.ConnectAsync(fixture.Configuration);
        var options = new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" };
        var first = new RedisDistributedLock(fixture.Connection, options);
        var second = new RedisDistributedLock(secondConnection, options);

        var acquisitions = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(index => (index % 2 == 0 ? first : second)
                .AcquireAsync("shared", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5))));

        Assert.Single(acquisitions, handle => handle is not null);
        var winner = Assert.Single(acquisitions, handle => handle is not null);
        await winner!.DisposeAsync();

        var afterRelease = await second.AcquireAsync("shared", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5));
        Assert.NotNull(afterRelease);
        await afterRelease!.DisposeAsync();
    }

    [RedisFact]
    public async Task FencingTokensIncreaseAcrossAcquisitions()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        var mutex = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });

        var fences = new List<long>();
        for (var index = 0; index < 3; index++)
        {
            var handle = Assert.IsAssignableFrom<IFencedLockHandle>(
                await mutex.AcquireAsync("fenced", TimeSpan.FromMinutes(1)));
            fences.Add(handle.FencingToken);
            await handle.DisposeAsync();
        }

        Assert.Equal(fences.Order().ToList(), fences);
        Assert.Equal(3, fences.Distinct().Count());
    }

    [RedisFact]
    public async Task StaleHolderReleaseDoesNotDeleteNewOwnersLease()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        var mutex = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });

        var stale = await mutex.AcquireAsync("stale", TimeSpan.FromMilliseconds(300));
        Assert.NotNull(stale);
        await Task.Delay(400);

        var current = await mutex.AcquireAsync("stale", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5));
        Assert.NotNull(current);

        await stale!.DisposeAsync();
        Assert.Null(await mutex.AcquireAsync("stale", TimeSpan.FromMinutes(1), TimeSpan.Zero));

        await current!.DisposeAsync();
    }

    [RedisFact]
    public async Task ExtendKeepsOwnershipAndFailsAfterLoss()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        var mutex = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });

        var handle = Assert.IsAssignableFrom<IFencedLockHandle>(
            await mutex.AcquireAsync("extend", TimeSpan.FromMilliseconds(400)));
        Assert.True(await handle.ExtendAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(350);
        Assert.Null(await mutex.AcquireAsync("extend", TimeSpan.FromMinutes(1), TimeSpan.Zero));

        await handle.DisposeAsync();
        Assert.False(await handle.ExtendAsync(TimeSpan.FromSeconds(5)));
    }

    [RedisFact]
    public async Task Acquire_ZeroWaitTimeoutIsSingleTryAndArgumentsAreValidated()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        var mutex = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });

        var held = await mutex.AcquireAsync("once", TimeSpan.FromMinutes(1), TimeSpan.Zero);
        Assert.NotNull(held);
        Assert.Null(await mutex.AcquireAsync("once", TimeSpan.FromMinutes(1), TimeSpan.Zero));
        await held!.DisposeAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => mutex.AcquireAsync("once", TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentException>(
            () => mutex.AcquireAsync("", TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new RedisDistributedLock(
                fixture.Connection,
                new RedisDistributedLockOptions { FenceRetention = TimeSpan.Zero }));
    }

    [RedisFact]
    public async Task FenceCounterIsPersistentByDefaultAndBoundedWhenRetentionFinite()
    {
        await using var fixture = await LockFixture.ConnectAsync();
        var persistent = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });
        var bounded = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions
            {
                KeyPrefix = fixture.Prefix + "lock:",
                FenceRetention = TimeSpan.FromMinutes(30)
            });
        var db = fixture.Connection.GetDatabase();

        await using (Assert.IsAssignableFrom<IFencedLockHandle>(
            await persistent.AcquireAsync("persisted", TimeSpan.FromMinutes(1))))
        {
            Assert.Null(await db.KeyTimeToLiveAsync(fixture.Prefix + "lock:{persisted}:fence"));
        }
        Assert.Null(await db.KeyTimeToLiveAsync(fixture.Prefix + "lock:{persisted}:fence"));

        await using (Assert.IsAssignableFrom<IFencedLockHandle>(
            await bounded.AcquireAsync("bounded", TimeSpan.FromMinutes(1))))
        {
            Assert.NotNull(await db.KeyTimeToLiveAsync(fixture.Prefix + "lock:{bounded}:fence"));
        }
    }

    [RedisFact]
    public async Task Acquire_RejectsKeysAndPrefixesContainingBraces()
    {
        // Audit: a leading '}' yields an empty Cluster hash tag and pushes the :fence suffix
        // outside it - lock and fence keys land in different slots and the fencing script's
        // co-slot assumption silently breaks. Fail closed at the API boundary instead.
        await using var fixture = await LockFixture.ConnectAsync();
        var lck = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });
        var badPrefix = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lo{ck:" });

        await Assert.ThrowsAsync<ArgumentException>(
            () => lck.AcquireAsync("}leading", TimeSpan.FromMinutes(1)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => lck.AcquireAsync("in{ner", TimeSpan.FromMinutes(1)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => lck.AcquireAsync("trailing}", TimeSpan.FromMinutes(1)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => badPrefix.AcquireAsync("clean-key", TimeSpan.FromMinutes(1)));

        await using var handle = Assert.IsAssignableFrom<IFencedLockHandle>(
            await lck.AcquireAsync("clean-key", TimeSpan.FromMinutes(1)));
    }

    [RedisFact]
    public async Task Extend_RenewsFenceCounterTtlUnderFiniteRetention()
    {
        // Audit: renewal only touched the lock key - with finite FenceRetention the counter
        // could expire mid-hold and the next token regressed. Extend must carry the fence TTL
        // forward with the lease.
        await using var fixture = await LockFixture.ConnectAsync();
        var lck = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions
            {
                KeyPrefix = fixture.Prefix + "lock:",
                FenceRetention = TimeSpan.FromSeconds(2)
            });
        var db = fixture.Connection.GetDatabase();
        var fenceKey = fixture.Prefix + "lock:{renewed}:fence";

        await using var handle = Assert.IsAssignableFrom<IFencedLockHandle>(
            await lck.AcquireAsync("renewed", TimeSpan.FromSeconds(5)));
        await Task.Delay(1100);
        var beforeExtend = await db.KeyTimeToLiveAsync(fenceKey);
        Assert.NotNull(beforeExtend);

        Assert.True(await handle.ExtendAsync(TimeSpan.FromSeconds(5)));
        var afterExtend = await db.KeyTimeToLiveAsync(fenceKey);

        Assert.NotNull(afterExtend);
        Assert.True(afterExtend > beforeExtend,
            $"fence TTL should be pushed forward by Extend (before={beforeExtend}, after={afterExtend})");
    }

    [RedisFact]
    public async Task Acquire_PollutedFenceCounterLeavesNoOrphanLease()
    {
        // Audit: SET NX ran before INCR - a non-integer counter errored the script after the
        // lease was already written, leaving an ownerless lease blocking the key until expiry.
        // The counter increments first now, so a polluted fence errors with no lease written.
        await using var fixture = await LockFixture.ConnectAsync();
        var lck = new RedisDistributedLock(
            fixture.Connection, new RedisDistributedLockOptions { KeyPrefix = fixture.Prefix + "lock:" });
        var db = fixture.Connection.GetDatabase();
        var lockKey = fixture.Prefix + "lock:{polluted}";
        var fenceKey = fixture.Prefix + "lock:{polluted}:fence";

        await db.StringSetAsync(fenceKey, "not-an-integer");
        await Assert.ThrowsAnyAsync<Exception>(
            () => lck.AcquireAsync("polluted", TimeSpan.FromSeconds(5), waitTimeout: TimeSpan.FromMilliseconds(50)));

        Assert.False(await db.KeyExistsAsync(lockKey), "errored acquire must not leave an ownerless lease");

        await db.StringSetAsync(fenceKey, "5");
        await using var handle = Assert.IsAssignableFrom<IFencedLockHandle>(
            await lck.AcquireAsync("polluted", TimeSpan.FromMinutes(1)));
        Assert.Equal(6, handle.FencingToken);
    }

    private class UnusedRedisProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new InvalidOperationException("Redis should not be reached in this test.");
    }
}
