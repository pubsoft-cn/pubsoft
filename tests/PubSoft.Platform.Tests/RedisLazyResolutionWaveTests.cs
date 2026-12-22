using Microsoft.Extensions.DependencyInjection;
using PubSoft.Caching;
using PubSoft.Caching.Redis;
using PubSoft.Security;
using PubSoft.Security.Redis;
using StackExchange.Redis;
using Xunit;

namespace PubSoft.Platform.Tests;

/// <summary>DI-resolving overloads keep multiplexer resolution lazy: registration must
/// survive an unreachable server so startup diagnostics can report posture, while missing
/// registration fails with a precise message at first use.</summary>
public sealed class RedisLazyResolutionWaveTests
{
    private static IServiceCollection AddLazyDeadMultiplexer(IServiceCollection services)
    {
        // lazy factory: Connect never runs during registration - the whole point of the pattern
        services.AddSingleton<IConnectionMultiplexer>(_ =>
            ConnectionMultiplexer.Connect("127.0.0.1:6399,connectTimeout=500"));
        return services;
    }

    [Fact]
    public void DiOverloadsRegisterAndBuildWithDeadRedis()
    {
        // registration + container build must not connect - startup stays alive for diagnostics
        var services = AddLazyDeadMultiplexer(new ServiceCollection())
            .AddPubSoftRedisCache()
            .AddPubSoftRedisDistributedLock()
            .AddPubSoftRedisNonceStore()
            .AddPubSoftRedisTokenDenylist()
            .AddPubSoftRedisRefreshTokenFamilyStore();
        using var sp = services.BuildServiceProvider();
        Assert.NotNull(sp); // reaching here without exception is the assertion
    }

    [Fact]
    public void CacheResolvesThroughRegisteredMultiplexer()
    {
        if (System.Environment.GetEnvironmentVariable("PUBSOFT_REDIS") is not { } conn) return;
        var sp = new ServiceCollection()
            .AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(conn))
            .AddPubSoftRedisCache()
            .BuildServiceProvider();
        Assert.IsAssignableFrom<ICache>(sp.GetRequiredService<ICache>());
    }

    [Fact]
    public void MissingMultiplexerFailsPreciselyAtFirstUse()
    {
        var sp = new ServiceCollection()
            .AddPubSoftRedisTokenDenylist()
            .BuildServiceProvider();
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ITokenDenylist>());
        Assert.Contains("requires a registered IConnectionMultiplexer", ex.Message);
    }

    [Fact]
    public void NonceStoreMissingMultiplexerFailsPreciselyAtFirstUse()
    {
        var sp = new ServiceCollection()
            .AddPubSoftRedisNonceStore()
            .BuildServiceProvider();
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<INonceStore>());
        Assert.Contains("requires a registered IConnectionMultiplexer", ex.Message);
    }

    [Fact]
    public async Task NonceStoreThroughDiOverloadRejectsReplay()
    {
        if (System.Environment.GetEnvironmentVariable("PUBSOFT_REDIS") is not { } conn) return;
        var sp = new ServiceCollection()
            .AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(conn))
            .AddPubSoftRedisNonceStore()
            .BuildServiceProvider();
        var store = sp.GetRequiredService<INonceStore>();
        var nonce = $"lazy-{Guid.NewGuid():N}";
        Assert.True(await store.TryUseAsync("test", nonce, DateTimeOffset.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken));
        Assert.False(await store.TryUseAsync("test", nonce, DateTimeOffset.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken));
    }
}
