using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Security;
using PubSoft.Security.Redis;
using StackExchange.Redis;
using Xunit;

namespace PubSoft.Platform.Tests;

/// <summary>Redis refresh-token family store: cross-instance rotation semantics (integration).</summary>
public sealed class RefreshTokenFamilyStoreWaveTests
{
    private const string RedisEnv = "PUBSOFT_REDIS";
    private static string? RedisConn => System.Environment.GetEnvironmentVariable(RedisEnv);

    [Fact]
    public void RegistrationRequiresMultiplexer()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentNullException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!));
    }

    [Fact]
    public void OptionsRejectInvalidValues()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.KeyPrefix = string.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.Database = -2));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.MaxSubjectLength = 0));
    }

    [Fact]
    public async Task RotateThenReuseRevokesFamilyAcrossInstances()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions { KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:" };
        // two store objects = two logical instances over the shared Redis
        var storeA = new RedisRefreshTokenFamilyStore(mux, options);
        var storeB = new RedisRefreshTokenFamilyStore(mux, options);
        var service = new RefreshTokenFamilyService(storeA, new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMinutes(10) });
        var serviceB = new RefreshTokenFamilyService(storeB);

        var issue = await service.IssueAsync("subject-int", TestContext.Current.CancellationToken);
        var rotated = await serviceB.RotateAsync(issue.Token, TestContext.Current.CancellationToken); // rotate via the other instance
        Assert.Equal(RefreshRotationVerdict.Rotated, rotated.Verdict);

        var replay = await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken); // replay on first instance
        Assert.Equal(RefreshRotationVerdict.ReuseDetected, replay.Verdict);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await serviceB.RotateAsync(rotated.NewToken!, TestContext.Current.CancellationToken)).Verdict);
    }


    [Fact]
    public async Task RevokeSubjectKeepsIndexWhenFamilyMarkerWriteFails()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions { KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:" };
        var normalStore = new RedisRefreshTokenFamilyStore(mux, options);
        var service = new RefreshTokenFamilyService(normalStore);
        var issue = await service.IssueAsync("subject-rs-failure", TestContext.Current.CancellationToken);
        var hash = TokenDenyIds.ForToken(issue.Token);
        var record = (await normalStore.GetByHashAsync(hash, TestContext.Current.CancellationToken))!;
        var subjectKey = options.KeyPrefix + "sub:subject-rs-failure";
        try
        {
            var failingStore = new RedisRefreshTokenFamilyStore(FailingMultiplexerProxy.Create(mux), options);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                failingStore.RevokeSubjectAsync("subject-rs-failure", DateTimeOffset.UtcNow.AddMinutes(5), TestContext.Current.CancellationToken).AsTask());

            Assert.NotEmpty(await mux.GetDatabase().SetMembersAsync(subjectKey));
            Assert.Equal(1, await normalStore.RevokeSubjectAsync("subject-rs-failure", DateTimeOffset.UtcNow.AddMinutes(5), TestContext.Current.CancellationToken));
            Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken)).Verdict);
        }
        finally
        {
            var db = mux.GetDatabase();
            await db.KeyDeleteAsync(options.KeyPrefix + "{f:" + record.FamilyId + "}:tok:" + hash);
            await db.KeyDeleteAsync(options.KeyPrefix + "{f:" + record.FamilyId + "}:fam");
            await db.KeyDeleteAsync(options.KeyPrefix + "tokptr:" + hash);
            await db.KeyDeleteAsync(subjectKey);
        }
    }

    [Fact]
    public async Task RevokeSubjectKillsAllFamilies()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions { KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:" };
        var service = new RefreshTokenFamilyService(new RedisRefreshTokenFamilyStore(mux, options));

        var a = await service.IssueAsync("subject-rs", TestContext.Current.CancellationToken);
        var b = await service.IssueAsync("subject-rs", TestContext.Current.CancellationToken);
        var other = await service.IssueAsync("subject-other", TestContext.Current.CancellationToken);

        Assert.Equal(2, await service.RevokeSubjectAsync("subject-rs", TestContext.Current.CancellationToken));
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(a.Token, TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(b.Token, TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.Rotated, (await service.RotateAsync(other.Token, TestContext.Current.CancellationToken)).Verdict);
    }
    private class FailingMultiplexerProxy : DispatchProxy
    {
        private IConnectionMultiplexer _inner = null!;
        public static IConnectionMultiplexer Create(IConnectionMultiplexer inner)
        {
            var proxy = DispatchProxy.Create<IConnectionMultiplexer, FailingMultiplexerProxy>();
            ((FailingMultiplexerProxy)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(_inner, args);
            return targetMethod.Name == nameof(IConnectionMultiplexer.GetDatabase)
                ? FailingDatabaseProxy.Create((IDatabase)result!)
                : result;
        }
    }

    private class FailingDatabaseProxy : DispatchProxy
    {
        private IDatabase _inner = null!;
        public static IDatabase Create(IDatabase inner)
        {
            var proxy = DispatchProxy.Create<IDatabase, FailingDatabaseProxy>();
            ((FailingDatabaseProxy)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(_inner, args);
            return targetMethod.Name == nameof(IDatabase.CreateBatch)
                ? FailingBatchProxy.Create((IBatch)result!)
                : result;
        }
    }

    private class FailingBatchProxy : DispatchProxy
    {
        private IBatch _inner = null!;
        public static IBatch Create(IBatch inner)
        {
            var proxy = DispatchProxy.Create<IBatch, FailingBatchProxy>();
            ((FailingBatchProxy)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IDatabase.StringSetAsync)
                && args?.Length > 0
                && args[0]?.ToString()?.Contains(":fam", StringComparison.Ordinal) == true)
                return Task.FromException<bool>(new InvalidOperationException("Injected family-marker write failure."));
            return targetMethod.Invoke(_inner, args);
        }
    }

}
