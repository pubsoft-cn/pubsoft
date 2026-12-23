using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Caching;
using PubSoft.Caching.Redis;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Redis cache registration.</summary>
public static class CachingRedisServiceCollectionExtensions
{
    /// <summary>Registers the Redis <see cref="ICache"/>.</summary>
    public static IServiceCollection AddPubSoftRedisCache(
        this IServiceCollection services,
        IConnectionMultiplexer connection,
        Action<RedisCacheOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connection);

        var options = new RedisCacheOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(connection);
        services.Replace(ServiceDescriptor.Singleton<ICache>(new RedisCache(connection, options)));
        services.AddSingleton<PubSoft.Monitoring.IStartupDiagnostics, RedisConnectionStartupDiagnostics>();
        return services;
    }

    /// <summary>
    /// Registers the Redis <see cref="ICache"/>, resolving the shared <see cref="IConnectionMultiplexer"/>
    /// from the service provider at first use. Prefer this overload for config-driven hosts: resolution
    /// stays lazy, so startup diagnostics can report an unreachable server instead of the registration
    /// crashing before the report runs.
    /// </summary>
    public static IServiceCollection AddPubSoftRedisCache(
        this IServiceCollection services,
        Action<RedisCacheOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new RedisCacheOptions();
        configure?.Invoke(options);
        services.Replace(ServiceDescriptor.Singleton<ICache>(
            sp => new RedisCache(RedisMultiplexerResolution.Resolve(sp, nameof(AddPubSoftRedisCache)), options)));
        services.AddSingleton<PubSoft.Monitoring.IStartupDiagnostics, RedisConnectionStartupDiagnostics>();
        return services;
    }
}