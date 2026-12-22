using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PubSoft.Auditing;
using PubSoft.EntityFrameworkCore.Auditing;
using PubSoft.Registration;

namespace PubSoft.EntityFrameworkCore;


/// <summary>Registration for EF audit persistence.</summary>
public static class AuditPersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the EF audit sink on <typeparamref name="TDbContext"/>. Requires a registered
    /// <see cref="PubSoft.Core.IIdGenerator"/>. Also enrolls a startup validator that fails loud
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
        services.AddScoped<IAuditSnapshotSink, EfCoreAuditSnapshotSink<TDbContext>>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AuditPersistenceStartupValidator<TDbContext>>());
        return services;
    }
}
