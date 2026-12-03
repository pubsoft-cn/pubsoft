using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Domain;
using PubSoft.Registration;

namespace PubSoft.AspNetCore;


/// <summary>Registration for per-request SaveChanges.</summary>
public static class PubSoftRequestSaveChangesExtensions
{
    /// <summary>
    /// <see cref="IApplicationBuilder.Properties"/> key an explicit
    /// <see cref="UsePubSoftRequestSaveChanges"/> mount sets at pipeline build time. The
    /// auto-mounted instance checks it per request and yields, so the explicit mount's ordering
    /// always takes precedence.
    /// </summary>
    internal const string ExplicitMountPropertyKey = "PubSoft.RequestSaveChanges.ExplicitMount";

    /// <summary>
    /// Registers the SaveChanges boundary and auto-mounts the middleware through an
    /// <see cref="IStartupFilter"/> - a single call wires both, so the middleware cannot be
    /// forgotten in <c>Configure</c>. For explicit ordering control call
    /// <see cref="UsePubSoftRequestSaveChanges"/> instead; mounting both is safe - the
    /// middleware runs once per request.
    /// </summary>
    [RegistersServices(typeof(PubSoftRequestSaveChanges))]
    public static IServiceCollection AddPubSoftRequestSaveChanges(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<PubSoftRequestSaveChanges>();
        services.AddScoped<ISaveChangesBoundary>(provider => provider.GetRequiredService<PubSoftRequestSaveChanges>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, RequestSaveChangesStartupFilter>());
        return services;
    }

    /// <summary>
    /// Adds the per-request SaveChanges middleware. Not needed when
    /// <see cref="AddPubSoftRequestSaveChanges"/> was called - that already auto-mounts it.
    /// When both are used, this explicit mount wins: its pipeline position applies, and the
    /// auto-mounted instance passes requests through.
    /// </summary>
    [RequiresServices(typeof(PubSoftRequestSaveChanges))]
    public static IApplicationBuilder UsePubSoftRequestSaveChanges(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        PipelineRegistrationGuard.WarnIfMissing(
            app,
            "PubSoft request save-changes middleware",
            "PubSoft.AspNetCore.RequestSaveChanges",
            typeof(PubSoftRequestSaveChanges));
        app.Properties[ExplicitMountPropertyKey] = true;
        return app.UseMiddleware<PubSoftRequestSaveChangesMiddleware>();
    }
}
