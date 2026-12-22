using System.Net;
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
        Assert.Throws<ArgumentNullException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore((StackExchange.Redis.IConnectionMultiplexer)null!));
    }

    [Fact]
    public void OptionsRejectInvalidValues()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.KeyPrefix = string.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.Database = -2));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.MaxSubjectLength = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.SaveMaxAttempts = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.SaveRetryInitialDelay = TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.SaveRetryMaxDelay = o.SaveRetryInitialDelay - TimeSpan.FromMilliseconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.RevocationScanPageSize = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddPubSoftRedisRefreshTokenFamilyStore(null!, o => o.MaxRevocationScanKeys = 0));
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

    [Fact]
    public async Task SaveRetriesTransientSubjectIndexFailureIdempotently()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions
        {
            KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:",
            SaveRetryInitialDelay = TimeSpan.FromMilliseconds(1),
            SaveRetryMaxDelay = TimeSpan.FromMilliseconds(2)
        };
        var state = new TransientSubjectIndexFailureState();
        var store = new RedisRefreshTokenFamilyStore(TransientFailureMultiplexerProxy.Create(mux, state), options);
        var service = new RefreshTokenFamilyService(store);
        RefreshTokenFamilyRecord? record = null;
        try
        {
            var issue = await service.IssueAsync("subject-save-retry", TestContext.Current.CancellationToken);
            Assert.True(state.SubjectIndexAttempts >= 2);
            record = await store.GetByHashAsync(TokenDenyIds.ForToken(issue.Token), TestContext.Current.CancellationToken);
            Assert.NotNull(record);
        }
        finally
        {
            if (record is not null)
                await CleanupRecordsAsync(mux, options, record.Subject, record);
        }
    }

    [Fact]
    public async Task SaveRejectsAlreadyExpiredRecord()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var store = new RedisRefreshTokenFamilyStore(mux, new RedisRefreshTokenFamilyStoreOptions { KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:" });
        var now = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new RefreshTokenFamilyRecord(
            new string('a', 64),
            "family-expired",
            "subject-expired",
            now.AddMinutes(-10),
            now.AddMinutes(-1),
            now.AddHours(1),
            Consumed: false), TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task RevokeSubjectScansTokenRecordsWhenSubjectIndexIsMissing()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions { KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:" };
        var store = new RedisRefreshTokenFamilyStore(mux, options);
        var service = new RefreshTokenFamilyService(store);
        var subject = "subject-scan-missing";
        var a = await service.IssueAsync(subject, TestContext.Current.CancellationToken);
        var b = await service.IssueAsync(subject, TestContext.Current.CancellationToken);
        var recordA = (await store.GetByHashAsync(TokenDenyIds.ForToken(a.Token), TestContext.Current.CancellationToken))!;
        var recordB = (await store.GetByHashAsync(TokenDenyIds.ForToken(b.Token), TestContext.Current.CancellationToken))!;
        var subjectKey = options.KeyPrefix + "sub:" + subject;
        try
        {
            Assert.True(await mux.GetDatabase().KeyDeleteAsync(subjectKey));

            Assert.Equal(2, await service.RevokeSubjectAsync(subject, TestContext.Current.CancellationToken));
            Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(TokenDenyIds.ForToken(a.Token), TestContext.Current.CancellationToken));
            Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(TokenDenyIds.ForToken(b.Token), TestContext.Current.CancellationToken));
        }
        finally
        {
            await CleanupRecordsAsync(mux, options, subject, recordA, recordB);
        }
    }

    [Fact]
    public async Task DisabledRevocationScanFallsBackToIndexOnlyByExplicitChoice()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions
        {
            KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:",
            RevocationScanFallbackEnabled = false
        };
        var store = new RedisRefreshTokenFamilyStore(mux, options);
        var service = new RefreshTokenFamilyService(store);
        var subject = "subject-scan-disabled";
        var issue = await service.IssueAsync(subject, TestContext.Current.CancellationToken);
        var hash = TokenDenyIds.ForToken(issue.Token);
        var record = (await store.GetByHashAsync(hash, TestContext.Current.CancellationToken))!;
        var subjectKey = options.KeyPrefix + "sub:" + subject;
        try
        {
            Assert.True(await mux.GetDatabase().KeyDeleteAsync(subjectKey));

            Assert.Equal(0, await service.RevokeSubjectAsync(subject, TestContext.Current.CancellationToken));
            Assert.Equal(RefreshConsumeResult.Consumed, await store.TryConsumeAsync(hash, TestContext.Current.CancellationToken));
        }
        finally
        {
            await CleanupRecordsAsync(mux, options, subject, record);
        }
    }

    [Fact]
    public async Task RevocationScanBudgetFailureIsLoud()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var options = new RedisRefreshTokenFamilyStoreOptions
        {
            KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:",
            RevocationScanPageSize = 1,
            MaxRevocationScanKeys = 1
        };
        var store = new RedisRefreshTokenFamilyStore(mux, options);
        var service = new RefreshTokenFamilyService(store);
        var subject = "subject-scan-capped";
        var a = await service.IssueAsync(subject, TestContext.Current.CancellationToken);
        var b = await service.IssueAsync(subject, TestContext.Current.CancellationToken);
        var recordA = (await store.GetByHashAsync(TokenDenyIds.ForToken(a.Token), TestContext.Current.CancellationToken))!;
        var recordB = (await store.GetByHashAsync(TokenDenyIds.ForToken(b.Token), TestContext.Current.CancellationToken))!;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RevokeSubjectAsync(subject, TestContext.Current.CancellationToken).AsTask());
        }
        finally
        {
            await CleanupRecordsAsync(mux, options, subject, recordA, recordB);
        }
    }

    [Fact]
    public async Task RevocationScanDoesNotScanResolvedClusterPrimaryTwice()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        var configuration = ConfigurationOptions.Parse(RedisConn);
        configuration.AllowAdmin = true;
        await using var mux = await ConnectionMultiplexer.ConnectAsync(configuration);
        var configuredEndpoint = mux.GetEndPoints().OfType<DnsEndPoint>().FirstOrDefault();
        if (configuredEndpoint is null)
            return; // external Redis supplied as direct IP endpoints — nothing to verify in this shape
        var cluster = mux.GetServer(configuredEndpoint).ClusterConfiguration;
        if (cluster is null)
            return; // standalone/proxied Redis has no duplicate cluster topology to verify
        var primariesAtConfiguredPort = cluster.Nodes
            .Where(node => !node.IsReplica
                && node.EndPoint is IPEndPoint ip
                && ip.Port == configuredEndpoint.Port)
            .ToArray();
        if (primariesAtConfiguredPort.Length != 1)
            return; // NATed or multi-homed topology cannot establish the DNS/IP alias reliably

        var options = new RedisRefreshTokenFamilyStoreOptions
        {
            KeyPrefix = $"pubsoft:rtf:{Guid.NewGuid():N}:",
            RevocationScanPageSize = 1,
            MaxRevocationScanKeys = 1
        };
        var store = new RedisRefreshTokenFamilyStore(mux, options);
        var subject = "subject-scan-cluster-dedup";
        var hash = new string('a', 64);
        var familyId = await FindFamilyIdOwnedByNodeAsync(mux.GetDatabase(), options, hash, primariesAtConfiguredPort[0]);
        var now = DateTimeOffset.UtcNow;
        var record = new RefreshTokenFamilyRecord(hash, familyId, subject, now, now.AddMinutes(10), now.AddHours(1), Consumed: false);
        await store.SaveAsync(record, TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(1, await store.RevokeSubjectAsync(subject, now.AddHours(1), TestContext.Current.CancellationToken));
        }
        finally
        {
            await CleanupRecordsAsync(mux, options, subject, record);
        }
    }

    private static async Task<string> FindFamilyIdOwnedByNodeAsync(
        IDatabase database,
        RedisRefreshTokenFamilyStoreOptions options,
        string tokenHash,
        ClusterNode node)
    {
        for (var attempt = 0; attempt < 2000; attempt++)
        {
            var familyId = $"scan-primary-{attempt}";
            var tokenKey = options.KeyPrefix + "{f:" + familyId + "}:tok:" + tokenHash;
            var slot = (long)await database.ExecuteAsync("CLUSTER", "KEYSLOT", tokenKey);
            if (node.Slots.Any(range => slot >= range.From && slot <= range.To))
                return familyId;
        }

        throw new InvalidOperationException("Unable to find a test family id owned by the configured Redis Cluster primary.");
    }

    private static async Task CleanupRecordsAsync(
        IConnectionMultiplexer mux,
        RedisRefreshTokenFamilyStoreOptions options,
        string subject,
        params RefreshTokenFamilyRecord[] records)
    {
        var db = mux.GetDatabase();
        foreach (var record in records)
        {
            await db.KeyDeleteAsync(options.KeyPrefix + "{f:" + record.FamilyId + "}:tok:" + record.TokenHash);
            await db.KeyDeleteAsync(options.KeyPrefix + "{f:" + record.FamilyId + "}:fam");
            await db.KeyDeleteAsync(options.KeyPrefix + "tokptr:" + record.TokenHash);
        }

        await db.KeyDeleteAsync(options.KeyPrefix + "sub:" + subject);
    }

    private sealed class TransientSubjectIndexFailureState
    {
        public int SubjectIndexAttempts;
    }

    private class TransientFailureMultiplexerProxy : DispatchProxy
    {
        private IConnectionMultiplexer _inner = null!;
        private TransientSubjectIndexFailureState _state = null!;

        public static IConnectionMultiplexer Create(IConnectionMultiplexer inner, TransientSubjectIndexFailureState state)
        {
            var proxy = DispatchProxy.Create<IConnectionMultiplexer, TransientFailureMultiplexerProxy>();
            var typed = (TransientFailureMultiplexerProxy)(object)proxy;
            typed._inner = inner;
            typed._state = state;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(_inner, args);
            return targetMethod.Name == nameof(IConnectionMultiplexer.GetDatabase)
                ? TransientFailureDatabaseProxy.Create((IDatabase)result!, _state)
                : result;
        }
    }

    private class TransientFailureDatabaseProxy : DispatchProxy
    {
        private IDatabase _inner = null!;
        private TransientSubjectIndexFailureState _state = null!;

        public static IDatabase Create(IDatabase inner, TransientSubjectIndexFailureState state)
        {
            var proxy = DispatchProxy.Create<IDatabase, TransientFailureDatabaseProxy>();
            var typed = (TransientFailureDatabaseProxy)(object)proxy;
            typed._inner = inner;
            typed._state = state;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IDatabase.ScriptEvaluateAsync)
                && args?.Length > 1
                && args[1] is RedisKey[] keys
                && keys.Length > 0
                && keys[0].ToString().Contains(":sub:", StringComparison.Ordinal)
                && Interlocked.Increment(ref _state.SubjectIndexAttempts) == 1)
                return Task.FromException<RedisResult>(new System.IO.IOException("Injected transient subject-index write failure."));
            return targetMethod.Invoke(_inner, args);
        }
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
