using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PubSoft.AspNetCore;

/// <summary>
/// Startup probe that fails the host when <c>/dev/*</c> endpoints are reachable outside
/// Development. <see cref="DevelopmentOnlyEndpointRouteBuilderExtensions"/> already makes
/// correctly-mapped development endpoints structurally absent outside Development, but
/// hand-rolled <c>app.MapPost("/dev/...")</c> endpoints bypass that helper silently. This
/// guard is the environment-monitoring backstop: it scans the materialized endpoint data
/// sources after every mapping is registered and before the server accepts traffic.
/// </summary>
/// <remarks>
/// Call shape is an explicit one-liner on the route builder -- the same propagation pattern as
/// <see cref="BinaryIntegrityProbe"/> -- wired by host templates after all endpoint mappings.
/// A hosted-service variant was considered and rejected on evidence: endpoints mapped on the
/// application in minimal hosting do not surface in the DI-injected
/// <c>IEnumerable&lt;EndpointDataSource&gt;</c> (observed: composite reports zero while the
/// route builder holds the mappings), so a service-based scan would silently pass while the
/// violation exists -- false confidence is worse than no probe. The explicit call sees the
/// route builder's own data sources, which is where minimal-hosting endpoints actually live.
/// </remarks>
/// <remarks>
/// Verdict ladder:
/// <list type="bullet">
/// <item>No <c>/dev/*</c> endpoints mapped -- silent pass.</item>
/// <item>Development environment -- informational log; the surface is legitimate here.</item>
/// <item>Outside Development with explicit opt-in <c>PubSoft:DevEndpoints:Enabled=true</c> --
/// loud warning, because an opt-in left behind in configuration is itself an accident class.</item>
/// <item>Outside Development without opt-in -- startup failure listing every offending route.</item>
/// </list>
/// </remarks>
public static class DevSurfaceGuard
{
    /// <summary>Route prefixes treated as development surface. Match is ordinal-ignore-case.</summary>
    public static readonly string[] DevSurfacePrefixes = ["/dev/", "/dev"];

    /// <summary>Scans the data sources and returns every route pattern under the dev surface.</summary>
    public static IReadOnlyList<string> FindDevSurfaceEndpoints(IEnumerable<EndpointDataSource> dataSources)
    {
        ArgumentNullException.ThrowIfNull(dataSources);
        var hits = new List<string>();
        foreach (var dataSource in dataSources)
        {
            foreach (var endpoint in dataSource.Endpoints)
            {
                if (endpoint is not RouteEndpoint routeEndpoint)
                {
                    continue;
                }
                var raw = routeEndpoint.RoutePattern.RawText;
                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }
                foreach (var prefix in DevSurfacePrefixes)
                {
                    // "/dev" matches only the exact root; "/dev/" matches everything beneath it.
                    var match = prefix.EndsWith('/')
                        ? raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(raw, prefix, StringComparison.OrdinalIgnoreCase);
                    if (match)
                    {
                        hits.Add(raw);
                        break;
                    }
                }
            }
        }
        return hits;
    }

    /// <summary>
    /// Evaluates the dev-surface verdict over the route builder's own data sources. Wire after
    /// every endpoint mapping and before <c>Run</c>/<c>RunAsync</c>:
    /// <code>DevSurfaceGuard.Enforce(app);</code>
    /// </summary>
    public static void Enforce(
        IEndpointRouteBuilder endpoints,
        IHostEnvironment? environment,
        IConfiguration? configuration,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        Enforce(endpoints.DataSources, environment, configuration, logger);
    }

    /// <summary>
    /// Evaluates the dev-surface verdict for the given endpoints. Throws
    /// <see cref="InvalidOperationException"/> when development endpoints are materialized
    /// outside Development without the explicit configuration opt-in.
    /// </summary>
    public static void Enforce(
        IEnumerable<EndpointDataSource> dataSources,
        IHostEnvironment? environment,
        IConfiguration? configuration,
        ILogger? logger = null)
    {
        var hits = FindDevSurfaceEndpoints(dataSources);
        if (hits.Count == 0)
        {
            return;
        }

        if (environment?.IsDevelopment() == true)
        {
            logger?.LogInformation(
                "Dev surface active: {Count} endpoint(s) under /dev/* ({Routes}). Legitimate in Development; " +
                "outside Development these must never be mapped — use MapDevelopmentOnly* so absence is structural.",
                hits.Count, string.Join(", ", hits));
            return;
        }

        var optedIn = string.Equals(
            configuration?[DevelopmentOnlyEndpointRouteBuilderExtensions.EnabledConfigurationKey],
            "true", StringComparison.OrdinalIgnoreCase);
        if (optedIn)
        {
            logger?.LogWarning(
                "Dev surface present outside Development under explicit opt-in {Key}: {Routes}. " +
                "Verify this opt-in is intentional for this environment — an opt-in left behind in configuration " +
                "ships a mint/debug surface to production.",
                DevelopmentOnlyEndpointRouteBuilderExtensions.EnabledConfigurationKey,
                string.Join(", ", hits));
            return;
        }

        throw new InvalidOperationException(
            $"Dev surface endpoints materialized outside Development: {string.Join(", ", hits)}. " +
            "Hand-rolled /dev/* mappings bypass the structural absence that MapDevelopmentOnly* guarantees. " +
            $"Either map them via MapDevelopmentOnly*, or set " +
            $"{DevelopmentOnlyEndpointRouteBuilderExtensions.EnabledConfigurationKey}=true as an explicit, " +
            "reviewed opt-in for this environment.");
    }
}
