using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PubSoft.Edge;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Remote edge sign-key provider registration.</summary>
public static class RemoteEdgeSignKeyServiceCollectionExtensions
{
    /// <summary>
    /// Registers a singleton <see cref="RemoteEdgeSignKeyProvider"/> as signing-key provider,
    /// legacy scheme-pin policy, and target-shape client policy provider.
    /// Options validate at registration: exactly one of <see cref="RemoteEdgeSignKeyOptions.FetchKeys"/>
    /// (legacy) or <see cref="RemoteEdgeSignKeyOptions.FetchClientPolicies"/> is required.
    /// </summary>
    public static IServiceCollection AddRemoteEdgeSignKeys(
        this IServiceCollection services, Action<RemoteEdgeSignKeyOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new RemoteEdgeSignKeyOptions();
        configure(options);
        options.Validate();

        services.TryAddSingleton(sp =>
            new RemoteEdgeSignKeyProvider(options, sp.GetService<ILogger<RemoteEdgeSignKeyProvider>>(), sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IEdgeSignKeyProvider>(sp => sp.GetRequiredService<RemoteEdgeSignKeyProvider>());
        services.TryAddSingleton<IEdgeSchemePolicy>(sp => sp.GetRequiredService<RemoteEdgeSignKeyProvider>());
        services.TryAddSingleton<IEdgeClientPolicyProvider>(sp => sp.GetRequiredService<RemoteEdgeSignKeyProvider>());
        services.TryAddSingleton<IEdgeSignKeyPoolStatus>(sp => sp.GetRequiredService<RemoteEdgeSignKeyProvider>());
        return services;
    }
}
