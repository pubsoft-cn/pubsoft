using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PubSoft.AspNetCore;


/// <summary>
/// Development-only endpoint mapping for minimal APIs -- the MVC-side counterpart of
/// <c>DevelopmentOnlyControllerConvention</c>. Outside Development (and absent explicit
/// configuration opt-in) the endpoint is <b>never mapped</b>: structurally absent rather
/// than discouraged by documentation. This is the fail-closed answer to hand-rolled
/// <c>/dev/*</c> endpoints shipping open mint/debug surfaces to production.
/// </summary>
public static class DevelopmentOnlyEndpointRouteBuilderExtensions
{
    /// <summary>Configuration key enabling development endpoints outside Development (explicit opt-in).</summary>
    public const string EnabledConfigurationKey = "PubSoft:DevEndpoints:Enabled";

    /// <summary>Whether development endpoints may be mapped in this application.</summary>
    public static bool DevelopmentEndpointsEnabled(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var environment = endpoints.ServiceProvider.GetService<IHostEnvironment>();
        if (environment?.IsDevelopment() == true)
            return true;
        // Fail-closed: missing environment/configuration evidence means NOT enabled.
        var configuration = endpoints.ServiceProvider.GetService<IConfiguration>();
        return string.Equals(configuration?[EnabledConfigurationKey], "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Maps a POST endpoint only when development endpoints are enabled; otherwise a no-op.</summary>
    public static void MapDevelopmentOnlyPost(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (DevelopmentEndpointsEnabled(endpoints))
            endpoints.MapPost(pattern, handler);
    }

    /// <summary>Maps a GET endpoint only when development endpoints are enabled; otherwise a no-op.</summary>
    public static void MapDevelopmentOnlyGet(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (DevelopmentEndpointsEnabled(endpoints))
            endpoints.MapGet(pattern, handler);
    }
}
