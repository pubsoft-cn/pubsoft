using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Authorization;

namespace Microsoft.AspNetCore.Builder;


/// <summary>Permission module descriptor export endpoint mapping for hosts.</summary>
public static class PermissionModuleDescriptorEndpointRouteBuilderExtensions
{
    private static readonly string[] s_getOnly = ["GET"];

    /// <summary>
    /// Maps <c>GET {pattern}</c> exporting the permission module descriptor document (format v1):
    /// the host's permission surface as a portable, content-hashed serialization. The endpoint is
    /// deliberately anonymous at the routing layer - the document is low-sensitivity metadata but
    /// still a reconnaissance surface, so hosts should attach authorization through the returned
    /// convention builder (<c>.RequireAuthorization(...)</c>); the package never presumes a
    /// permission model. Fail-closed at map time: <see cref="PermissionModuleDescriptorEndpointOptions.ServiceName"/>
    /// is required, and mapping without a registered <see cref="PermissionModuleDiscovery"/>
    /// (<c>AddPermissionModuleDiscovery</c>) throws. The scan requires MVC controller infrastructure -
    /// permission discovery is controller-metadata based by design. Responses are
    /// <c>Cache-Control: no-store</c> so import/curation loops never diff a stale snapshot.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <param name="pattern">Route pattern for the descriptor endpoint.</param>
    /// <param name="configure">Optional endpoint posture configuration.</param>
    public static IEndpointConventionBuilder MapPubSoftPermissionModuleDescriptor(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<PermissionModuleDescriptorEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (!pattern.StartsWith('/'))
            throw new ArgumentException("The descriptor endpoint pattern must be absolute (start with '/').", nameof(pattern));

        var options = (configure is null ? new PermissionModuleDescriptorEndpointOptions() : ApplyConfigure(configure)).Validate();

        using (var probe = endpoints.ServiceProvider.CreateScope())
        {
            if (probe.ServiceProvider.GetService<PermissionModuleDiscovery>() is null)
                throw new InvalidOperationException(
                    "MapPubSoftPermissionModuleDescriptor requires the discovery scanner registered - " +
                    "call services.AddPermissionModuleDiscovery() first.");
        }

        // Fixed-signature RequestDelegate mapping: the Delegate-based convenience overloads reflect
        // over the handler signature at runtime, which is incompatible with the package's AOT contract.
        // Serialization is explicit through the source-generated wire context for the same reason.
        RequestDelegate handler = http => DescriptorAsync(http, options);
        return endpoints.MapMethods(pattern, s_getOnly, handler);
    }

    private static PermissionModuleDescriptorEndpointOptions ApplyConfigure(Action<PermissionModuleDescriptorEndpointOptions> configure)
    {
        var options = new PermissionModuleDescriptorEndpointOptions();
        configure(options);
        return options;
    }

    private static async Task DescriptorAsync(HttpContext http, PermissionModuleDescriptorEndpointOptions options)
    {
        var discovery = http.RequestServices.GetRequiredService<PermissionModuleDiscovery>();
        var modules = discovery.Scan();
        var entries = PermissionModuleDescriptorProjection.Project(modules, options.ServiceName);
        var clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var document = new PermissionModuleDescriptorDocument
        {
            FormatVersion = 1,
            Service = options.ServiceName,
            GeneratedAt = clock.GetUtcNow(),
            ContentHash = PermissionModuleDescriptorCanonicalizer.ComputeModulesHash(entries),
            Modules = entries.ToList(),
        };
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(
                http.Response.Body,
                document,
                PermissionModuleDescriptorJsonContext.Default.PermissionModuleDescriptorDocument,
                http.RequestAborted)
            .ConfigureAwait(false);
    }
}
