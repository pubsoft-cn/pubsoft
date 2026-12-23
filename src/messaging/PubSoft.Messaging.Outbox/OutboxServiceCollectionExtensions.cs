using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Messaging.Outbox;
using PubSoft.MultiTenancy;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Registration for the transactional outbox.</summary>
public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Registers catalog-backed tenant scope enumeration. Requires a scoped <see cref="ITenantAppService"/>
    /// registration and a scoped tenant context resolvable as <see cref="PubSoft.Domain.ScopedTenantContext"/>.
    /// </summary>
    public static IServiceCollection AddPubSoftTenantOutboxScopeProvider(
        this IServiceCollection services,
        Action<TenantOutboxScopeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new TenantOutboxScopeOptions();
        configure?.Invoke(options);
        if (!options.IsValid(out var error))
            throw new ArgumentException(error, nameof(configure));
        services.TryAddSingleton(options);
        services.TryAddSingleton<IOutboxTenantScopeInitializer, ScopedTenantOutboxScopeInitializer>();
        services.TryAddSingleton<IOutboxScopeProvider, TenantOutboxScopeProvider>();
        return services;
    }

    /// <summary>Registers the polling background worker.</summary>
    public static IServiceCollection AddPubSoftOutboxWorker(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, OutboxBackgroundService>());
        return services;
    }
}
