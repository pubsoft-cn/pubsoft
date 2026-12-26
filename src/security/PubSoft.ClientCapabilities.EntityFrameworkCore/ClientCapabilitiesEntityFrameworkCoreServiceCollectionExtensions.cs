using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registration for the EF-backed client capability grant store.</summary>
public static class ClientCapabilitiesEntityFrameworkCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="EfCoreClientCapabilityGrantStore{TDbContext}"/> as the
    /// <see cref="IClientCapabilityGrantStore"/>. The host DbContext must map the table via
    /// <see cref="ClientCapabilityStateModelBuilderExtensions.ConfigurePubSoftClientCapabilityState"/>
    /// and own the migration; the store creates no schema by itself.
    /// </summary>
    public static IServiceCollection AddPubSoftEfCoreClientCapabilityStore<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IClientCapabilityGrantStore, EfCoreClientCapabilityGrantStore<TDbContext>>();
        return services;
    }
}
