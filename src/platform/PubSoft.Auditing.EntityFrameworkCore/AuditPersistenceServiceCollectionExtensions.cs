using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PubSoft.Auditing;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.Core;
using PubSoft.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registration for EF audit persistence.</summary>
public static class AuditPersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the EF audit sink on <typeparamref name="TDbContext"/>. Requires a registered
    /// <see cref="PubSoft.Core.IIdGenerator"/>; a host-registered concrete
    /// <see cref="SnowflakeIdGenerator"/> is aliased to it automatically (never created, never
    /// guessed - use <c>AddPubSoftIdGenerator</c> when the host has no generator yet). Also
    /// enrolls a startup validator that fails loud
    /// when the audit entities are not mapped in the model (missing
    /// <c>ConfigurePubSoftAuditPersistence</c> in <c>OnModelCreating</c>) or when a registered
    /// <see cref="ISaveChangesHook"/> cannot reach the context constructor - both otherwise
    /// degrade auditing silently.
    /// </summary>
    [RegistersServices(typeof(IAuditSnapshotSink), typeof(IAuditLogWriter))]
    public static IServiceCollection AddPubSoftEfCoreAuditPersistence<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        // Alias-only bridge: a host that registered a concrete SnowflakeIdGenerator for business
        // ids should not hand-copy the interface alias. This never creates a generator and never
        // guesses a worker id - the factory resolves whatever is registered and otherwise fails
        // with assembly guidance instead of a bare service-resolution error.
        services.TryAddSingleton<IIdGenerator>(provider =>
            provider.GetService<SnowflakeIdGenerator>()
            ?? throw new InvalidOperationException(
                "PubSoft.Core.IIdGenerator is required for snowflake audit ids but nothing is registered. " +
                "Register one with services.AddPubSoftIdGenerator(workerId) or its configuration-bound overload; " +
                "a host-registered concrete SnowflakeIdGenerator is aliased automatically."));
        services.AddScoped<IAuditSnapshotSink, EfCoreAuditSnapshotSink<TDbContext>>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AuditPersistenceStartupValidator<TDbContext>>());
        return services;
    }
    /// <summary>
    /// Registers the read-side audit query service for <typeparamref name="TDbContext"/> - list and
    /// detail queries with tenant fail-closed scoping. Enrolls the same startup validator as the
    /// write side (deduplicated when both are registered): a read-only host whose model misses the
    /// audit entities would otherwise serve empty pages with no error. Independent of
    /// <c>AddPubSoftEfCoreAuditPersistence</c> so query-only hosts (read replicas, reporting
    /// surfaces) do not pay for the write pipeline.
    /// </summary>
    [RegistersServices(typeof(AuditLogQueryService<>))]
    public static IServiceCollection AddPubSoftAuditQuery<TDbContext>(this IServiceCollection services)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<AuditLogQueryService<TDbContext>>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AuditPersistenceStartupValidator<TDbContext>>());
        return services;
    }

    /// <summary>Registers the audit change-capture hook.</summary>
    [PubSoft.Core.RegistersServices(typeof(IAuditChangeCollector), typeof(IAuditScope), typeof(ISaveChangesHook))]
    public static IServiceCollection AddPubSoftAuditChangeCapture(
        this IServiceCollection services,
        Action<AuditChangeCollectorOptions>? configure = null,
        Action<AuditScopeOptions>? configureScope = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AuditChangeCollectorOptions();
        configure?.Invoke(options);
        var validatedOptions = options.CloneAndValidate();
        var scopeOptions = new AuditScopeOptions();
        configureScope?.Invoke(scopeOptions);

        services.AddScoped(_ => validatedOptions);
        services.AddScoped(_ => scopeOptions);
        services.AddScoped<IAuditChangeCollector, AuditChangeCollector>();
        services.AddScoped<IAuditScope, AuditScope>();
        services.AddScoped<ISaveChangesHook, AuditChangeCaptureHook>();
        return services;
    }

}
