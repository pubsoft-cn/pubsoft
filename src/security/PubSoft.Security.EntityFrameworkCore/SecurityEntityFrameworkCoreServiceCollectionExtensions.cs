using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Security;
using PubSoft.Security.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>DI registration for the EF-backed security stores.</summary>
public static class SecurityEntityFrameworkCoreServiceCollectionExtensions
{
    /// <summary>
    /// Swaps <see cref="IRefreshTokenFamilyStore"/> for the EF-backed implementation on
    /// <typeparamref name="TDbContext"/>. Requires the host DbContext registered, the tables
    /// mapped via <see cref="SecurityStateModelBuilderExtensions.ConfigurePubSoftSecurityState"/>,
    /// and a registered <see cref="PubSoft.Core.IIdGenerator"/>.
    /// </summary>
    public static IServiceCollection AddPubSoftEfCoreRefreshTokenFamilyStore<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<IRefreshTokenFamilyStore, EfCoreRefreshTokenFamilyStore<TDbContext>>());
        return services;
    }

    /// <summary>
    /// Swaps <see cref="ITokenDenylist"/> for the EF-backed implementation on
    /// <typeparamref name="TDbContext"/>. Same requirements as the refresh family store.
    /// </summary>
    public static IServiceCollection AddPubSoftEfCoreTokenDenylist<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<ITokenDenylist, EfCoreTokenDenylist<TDbContext>>());
        return services;
    }

    /// <summary>
    /// Swaps <see cref="ISubjectRevocationEpochStore"/> for the EF-backed implementation on
    /// <typeparamref name="TDbContext"/>. Same requirements as the token denylist.
    /// </summary>
    public static IServiceCollection AddPubSoftEfCoreSubjectRevocationEpochStore<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<ISubjectRevocationEpochStore, EfCoreSubjectRevocationEpochStore<TDbContext>>());
        return services;
    }

    /// <summary>Registers the EF permission-grant provider.</summary>
    public static IServiceCollection AddPubSoftEfCorePermissionGrantProvider<TDbContext>(this IServiceCollection services)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IPermissionGrantProvider, EfCorePermissionGrantProvider<TDbContext>>();
        return services;
    }

    /// <summary>Registers the EF permission-grant manager.</summary>
    public static IServiceCollection AddPubSoftEfCorePermissionGrantManager<TDbContext>(this IServiceCollection services)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<EfCorePermissionGrantManager<TDbContext>>();
        return services;
    }

    /// <summary>Registers the EF role-data-scope provider.</summary>
    public static IServiceCollection AddPubSoftEfCoreRoleDataScopeProvider<TDbContext>(this IServiceCollection services)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IRoleDataScopeProvider, EfCoreRoleDataScopeProvider<TDbContext>>();
        return services;
    }

}
