using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Security;
using PubSoft.Security.Redis;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>DI registration for the Redis subject revocation epoch store.</summary>
public static class RedisSubjectRevocationEpochStoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="RedisSubjectRevocationEpochStore"/> as the shared
    /// <see cref="ISubjectRevocationEpochStore"/> over an existing connection. The store is the
    /// revocation-epoch source of truth - all validator instances must share the same Redis,
    /// database, and prefix, or revocation events never reach sibling instances.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="connection">Shared connection multiplexer.</param>
    /// <param name="configure">Optional bounded options.</param>
    public static IServiceCollection AddPubSoftRedisSubjectRevocationEpochStore(
        this IServiceCollection services,
        IConnectionMultiplexer connection,
        Action<RedisSubjectRevocationEpochStoreOptions>? configure = null)
    {
        var options = new RedisSubjectRevocationEpochStoreOptions();
        configure?.Invoke(options);
        options.Validate();
        ArgumentNullException.ThrowIfNull(connection);
        services.TryAddSingleton<ISubjectRevocationEpochStore>(_ => new RedisSubjectRevocationEpochStore(connection, options));
        return services;
    }

    /// <summary>
    /// Registers the Redis <see cref="ISubjectRevocationEpochStore"/>, resolving the shared
    /// <see cref="IConnectionMultiplexer"/> from the service provider at first use - resolution
    /// stays lazy so startup diagnostics can report an unreachable server instead of crashing
    /// the host before diagnostics run.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional bounded options.</param>
    public static IServiceCollection AddPubSoftRedisSubjectRevocationEpochStore(
        this IServiceCollection services,
        Action<RedisSubjectRevocationEpochStoreOptions>? configure = null)
    {
        var options = new RedisSubjectRevocationEpochStoreOptions();
        configure?.Invoke(options);
        options.Validate();
        services.TryAddSingleton<ISubjectRevocationEpochStore>(provider =>
            new RedisSubjectRevocationEpochStore(RedisMultiplexerResolution.Resolve(provider, "AddPubSoftRedisSubjectRevocationEpochStore"), options));
        return services;
    }
}
