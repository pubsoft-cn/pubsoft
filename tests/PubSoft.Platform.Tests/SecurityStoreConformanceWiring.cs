using PubSoft.Security;
using PubSoft.Security.Conformance;
using PubSoft.Security.Redis;
using StackExchange.Redis;

namespace PubSoft.Core.Tests;

/// <summary>Conformance wiring for the Redis nonce store over the integration cluster.</summary>
public sealed class RedisNonceStoreConformanceTests : NonceStoreConformance
{
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override INonceStore? TryCreateStore()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisNonceStore(connection, new RedisNonceStoreOptions
        {
            KeyPrefix = $"pubsoft:test:nonceconf:{Guid.NewGuid():N}:",
        });
    }
}

/// <summary>Conformance wiring for the Redis token denylist over the integration cluster.</summary>
public sealed class RedisTokenDenylistConformanceTests : TokenDenylistConformance
{
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override ITokenDenylist? TryCreateDenylist()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisTokenDenylist(connection, new RedisTokenDenylistOptions
        {
            KeyPrefix = $"pubsoft:test:denyconf:{Guid.NewGuid():N}:",
        });
    }
}

/// <summary>Conformance wiring for the Redis refresh-token family store over the integration cluster.</summary>
public sealed class RedisRefreshTokenFamilyStoreConformanceTests : RefreshTokenFamilyStoreConformance
{
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override IRefreshTokenFamilyStore? TryCreateStore()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisRefreshTokenFamilyStore(connection, new RedisRefreshTokenFamilyStoreOptions
        {
            KeyPrefix = $"pubsoft:test:famconf:{Guid.NewGuid():N}:",
        });
    }
}

/// <summary>Conformance wiring for the Redis subject revocation epoch store over the integration cluster.</summary>
public sealed class RedisSubjectRevocationEpochStoreConformanceTests : SubjectRevocationEpochStoreConformance
{
    private static readonly Lazy<IConnectionMultiplexer?> SharedConnection = new(() =>
    {
        var configuration = Environment.GetEnvironmentVariable("PUBSOFT_REDIS");
        return string.IsNullOrWhiteSpace(configuration) ? null : ConnectionMultiplexer.Connect(configuration);
    });

    protected override ISubjectRevocationEpochStore? TryCreateStore()
    {
        if (SharedConnection.Value is not { } connection)
            return null;

        return new RedisSubjectRevocationEpochStore(connection, new RedisSubjectRevocationEpochStoreOptions
        {
            KeyPrefix = $"pubsoft:test:revepochconf:{Guid.NewGuid():N}:",
        });
    }
}
