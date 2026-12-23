using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Security;
using PubSoft.Security.Redis;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Redis nonce-store registration.</summary>
public static class RedisNonceStoreServiceCollectionExtensions
{
    /// <summary>Registers the Redis <see cref="INonceStore"/>.</summary>
    public static IServiceCollection AddPubSoftRedisNonceStore(
        this IServiceCollection services,
        IConnectionMultiplexer connection,
        Action<RedisNonceStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connection);

        var options = new RedisNonceStoreOptions();
        configure?.Invoke(options);
        var validatedOptions = options.CloneAndValidate();
        services.Replace(ServiceDescriptor.Singleton<INonceStore>(
            new RedisNonceStore(connection, validatedOptions)));
        return services;
    }

    /// <summary>
    /// Registers the Redis <see cref="INonceStore"/>, resolving the shared
    /// <see cref="IConnectionMultiplexer"/> from the service provider at first use - resolution
    /// stays lazy so startup diagnostics can report an unreachable server instead of crashing
    /// before the report runs.
    /// </summary>
    public static IServiceCollection AddPubSoftRedisNonceStore(
        this IServiceCollection services,
        Action<RedisNonceStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new RedisNonceStoreOptions();
        configure?.Invoke(options);
        var validatedOptions = options.CloneAndValidate();
        services.Replace(ServiceDescriptor.Singleton<INonceStore>(
            sp => new RedisNonceStore(RedisMultiplexerResolution.Resolve(sp, nameof(AddPubSoftRedisNonceStore)), validatedOptions)));
        return services;
    }
}