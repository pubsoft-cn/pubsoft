using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace PubSoft.Security.Redis;

/// <summary>Shared resolution for DI-based overloads: precise failure when no multiplexer is registered.</summary>
internal static class RedisMultiplexerResolution
{
    internal static IConnectionMultiplexer Resolve(IServiceProvider services, string registration) =>
        services.GetService<IConnectionMultiplexer>()
        ?? throw new InvalidOperationException(
            $"{registration} requires a registered IConnectionMultiplexer. Register one - a lazy " +
            "factory (TryAddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(...))) " +
            "keeps startup alive for diagnostics when the server is unreachable - or use the " +
            "config-driven AddPubSoftCache path, which registers one.");
}
