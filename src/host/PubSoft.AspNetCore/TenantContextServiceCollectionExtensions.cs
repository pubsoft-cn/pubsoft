using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Domain;
using PubSoft.Registration;

namespace PubSoft.AspNetCore;


/// <summary>Registration for the HTTP tenant context.</summary>
public static class TenantContextServiceCollectionExtensions
{
    /// <summary>Registers the HTTP-context tenant resolver.</summary>
    [RegistersServices(typeof(ITenantContext))]
    public static IServiceCollection AddPubSoftTenantContext(
        this IServiceCollection services, Action<HttpContextTenantOptions>? configure = null)
    {
        var options = new HttpContextTenantOptions();
        configure?.Invoke(options);
        services.AddScoped<ITenantContext>(sp =>
            new HttpContextTenantContext(sp.GetRequiredService<IHttpContextAccessor>(), options));
        return services;
    }
}
