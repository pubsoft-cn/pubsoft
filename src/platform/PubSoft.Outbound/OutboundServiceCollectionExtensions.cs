using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Contracts;

namespace PubSoft.Outbound;


/// <summary>Outbound registration.</summary>
public static class OutboundServiceCollectionExtensions
{
    /// <summary>Scans assemblies for contracts and registers the registry + engine.</summary>
    [RequiresUnreferencedCode("Contract registration scans assemblies for contract types that may be trimmed.")]
    public static IServiceCollection AddOutboundContracts(
        this IServiceCollection services,
        Action<OutboundContractOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new OutboundContractOptions();
        configure(options);
        ArgumentNullException.ThrowIfNull(options.NamingPolicy);
        var assemblies = options.Assemblies.Distinct().ToArray();

        services.AddSingleton<IOutboundContractRegistry>(_ =>
        {
            var registry = new OutboundContractRegistry(options.NamingPolicy);
            foreach (var assembly in assemblies)
                registry.ScanAssembly(assembly);
            return registry;
        });
        services.AddSingleton<IOutboundEngine, OutboundEngine>();
        return services;
    }

    /// <summary>
    /// Registers an empty contract registry + engine without assembly scanning - the
    /// reflection-free (AOT/trimming) registration path. Register contracts explicitly via
    /// <see cref="IOutboundContractRegistry.Register"/> at host startup, with
    /// <see cref="ApiContractMetadata.RequiredValidator"/> and <see cref="OutboundContractFieldSet"/>
    /// for a fully delegate-driven pipeline.
    /// </summary>
    public static IServiceCollection AddOutboundEngine(
        this IServiceCollection services,
        INamingPolicy? namingPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IOutboundContractRegistry>(_ => new OutboundContractRegistry(namingPolicy ?? CamelCaseNamingPolicy.Instance));
        services.AddSingleton<IOutboundEngine, OutboundEngine>();
        return services;
    }

    /// <summary>Registers the external-facing outbound SDK facade.</summary>
    public static IServiceCollection AddExternalOutboundSdk(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IOutboundSdk, ExternalOutboundSdk>();
        return services;
    }
}
