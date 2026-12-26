using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.ClientCapabilities;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registration for the client capability evaluation machinery.</summary>
public static class ClientCapabilityServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IClientCapabilityEvaluator"/> with the cache discipline of
    /// <see cref="ClientCapabilityOptions"/>. Requires an <see cref="IClientCapabilityGrantStore"/>
    /// registration (a storage provider package such as the EF Core one) and an
    /// <see cref="PubSoft.Caching.ICache"/> (<c>AddPubSoftMemoryCache</c> covers single-instance
    /// hosts); both are resolved by the startup check so a missing registration fails fast instead
    /// of surfacing as a 500 on the first gated request.
    /// </summary>
    public static IServiceCollection AddPubSoftClientCapabilities(
        this IServiceCollection services,
        Action<ClientCapabilityOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (configure is not null)
            services.Configure(configure);
        else
            services.Configure<ClientCapabilityOptions>(_ => { });
        services.TryAddSingleton<IClientCapabilityEvaluator, ClientCapabilityEvaluator>();
        services.AddPubSoftStartupCheck(
            "PubSoft.ClientCapabilities",
            provider =>
            {
                _ = provider.GetRequiredService<IClientCapabilityGrantStore>();
                _ = provider.GetRequiredService<PubSoft.Caching.ICache>();
                _ = provider.GetRequiredService<IClientCapabilityEvaluator>();
            });
        return services;
    }
}
