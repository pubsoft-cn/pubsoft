using PubSoft.Caching.Redis;
using StackExchange.Redis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Redis health-check registration.</summary>
public static class RedisHealthCheckExtensions
{
    /// <summary>Registers the Redis PING health check against the registered <see cref="IConnectionMultiplexer"/>.</summary>
    public static IHealthChecksBuilder AddPubSoftRedisCheck(this IHealthChecksBuilder builder, string name = "redis")
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddCheck<RedisHealthCheck>(name);
    }
}
