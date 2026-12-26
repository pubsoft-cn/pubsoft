using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Authorization;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Permission discovery registration.</summary>
public static class PermissionModuleDiscoveryExtensions
{
    /// <summary>Registers the module scanner.</summary>
    public static IServiceCollection AddPermissionModuleDiscovery(
        this IServiceCollection services, Action<PermissionModuleDiscoveryOptions>? configure = null)
    {
        if (configure is not null)
            services.Configure(configure);
        services.AddSingleton<PermissionModuleDiscovery>();
        return services;
    }

    /// <summary>Registers the hosted auto-registration service.</summary>
    /// <remarks>
    /// Hosted services start in dependency-injection registration order unless HostOptions.ServicesStartConcurrently is enabled.
    /// When a sink requires a provisioned client row, register the client-provisioning hosted service before this service.
    /// A sink can remove that ordering dependency by ensuring the client row inside its registration implementation.
    /// </remarks>
    public static IServiceCollection AddPermissionModuleAutoRegistration(
        this IServiceCollection services)
        => AddPermissionModuleAutoRegistrationCore(services, null);

    /// <summary>Registers the hosted auto-registration service.</summary>
    /// <remarks>
    /// Hosted services start in dependency-injection registration order unless HostOptions.ServicesStartConcurrently is enabled.
    /// When a sink requires a provisioned client row, register the client-provisioning hosted service before this service.
    /// A sink can remove that ordering dependency by ensuring the client row inside its registration implementation.
    /// </remarks>
    public static IServiceCollection AddPermissionModuleAutoRegistration(
        this IServiceCollection services, Action<PermissionModuleAutoRegistrationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddPermissionModuleAutoRegistrationCore(services, configure);
    }

    private static IServiceCollection AddPermissionModuleAutoRegistrationCore(
        IServiceCollection services, Action<PermissionModuleAutoRegistrationOptions>? configure)
    {
        services.AddOptions();
        if (configure is not null)
            services.Configure(configure);
        // Register through a factory: the legacy IEnumerable-sink constructor remains public for
        // binary compatibility, and constructor selection otherwise sees both forms as activatable.
        services.AddHostedService(provider => new PermissionModuleAutoRegistrar(
            provider.GetRequiredService<PermissionModuleDiscovery>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptions<PermissionModuleAutoRegistrationOptions>>(),
            provider.GetRequiredService<ILogger<PermissionModuleAutoRegistrar>>(),
            provider.GetService<IOptions<PermissionModuleDescriptorOptions>>()));
        return services;
    }
}
