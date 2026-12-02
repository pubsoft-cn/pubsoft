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
        return app.UseMiddleware<PubSoftRequestSaveChangesMiddleware>();
    }
}
