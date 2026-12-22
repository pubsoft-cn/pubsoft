using Microsoft.Extensions.DependencyInjection;
using PubSoft.Monitoring;
using StackExchange.Redis;

namespace PubSoft.Caching.Redis;

/// <summary>Reports when no shared Redis connection is registered -- cache/lock paths diverge across replicas.</summary>
public sealed class RedisConnectionStartupDiagnostics : IStartupDiagnostics
{
    private readonly IServiceProvider _services;

    /// <summary>Creates the provider.</summary>
    public RedisConnectionStartupDiagnostics(IServiceProvider services) => _services = services;

    /// <inheritdoc />
    public IEnumerable<StartupDiagnosticsEntry> Collect()
    {
        IConnectionMultiplexer? multiplexer = null;
        Exception? resolutionFailure = null;
        try
        {
            // Resolution can itself fail: the config-driven registration connects lazily at
            // first resolution, so an unreachable server surfaces here as a connection
            // exception. Report it as a posture entry instead of throwing past the collector.
            multiplexer = _services.GetService<IConnectionMultiplexer>();
        }
        catch (Exception ex)
        {
            resolutionFailure = ex;
        }

        if (resolutionFailure is not null)
            return [new StartupDiagnosticsEntry("redis-connection",
                StartupDiagnosticsStatus.Error,
                $"IConnectionMultiplexer registered but unreachable at startup: {resolutionFailure.GetType().Name} - cache/nonce/lock paths will fail until Redis is reachable")];

        if (multiplexer is null)
            return [new StartupDiagnosticsEntry("redis-connection",
                StartupDiagnosticsStatus.Warning,
                "no IConnectionMultiplexer registered - cache, nonce and lock paths fall back to process-local state and diverge across replicas")];

        return [new StartupDiagnosticsEntry("redis-connection",
            StartupDiagnosticsStatus.Ok,
            "IConnectionMultiplexer registered - shared cache/nonce/lock posture")];
    }
}
