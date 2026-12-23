using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Caching;
using PubSoft.Caching.Redis;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Redis lock registration.</summary>
public static class RedisDistributedLockServiceCollectionExtensions
{
    /// <summary>
    /// Registers a Redis-backed <see cref="IDistributedLock"/> using the shared
    /// <see cref="IConnectionMultiplexer"/> supplied by the host.
    /// </summary>
    public static IServiceCollection AddPubSoftRedisDistributedLock(
        this IServiceCollection services,
        IConnectionMultiplexer connection,
        Action<RedisDistributedLockOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connection);

        var options = new RedisDistributedLockOptions();
        configure?.Invoke(options);
        services.Replace(ServiceDescriptor.Singleton<IDistributedLock>(new RedisDistributedLock(connection, options)));
        return services;
    }

    /// <summary>
    /// Registers a Redis-backed <see cref="IDistributedLock"/>, resolving the shared
    /// <see cref="IConnectionMultiplexer"/> from the service provider at first use - resolution
    /// stays lazy so startup diagnostics can report an unreachable server instead of crashing
    /// before the report runs.
    /// </summary>
    public static IServiceCollection AddPubSoftRedisDistributedLock(
        this IServiceCollection services,
        Action<RedisDistributedLockOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new RedisDistributedLockOptions();
        configure?.Invoke(options);
        services.Replace(ServiceDescriptor.Singleton<IDistributedLock>(
            sp => new RedisDistributedLock(RedisMultiplexerResolution.Resolve(sp, nameof(AddPubSoftRedisDistributedLock)), options)));
        return services;
    }
}
