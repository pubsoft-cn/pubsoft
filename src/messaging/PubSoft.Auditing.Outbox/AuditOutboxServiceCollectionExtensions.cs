using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Auditing;
using PubSoft.Auditing.Outbox;
using PubSoft.EntityFrameworkCore;
using PubSoft.Registration;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Audit-to-outbox forwarding registration.</summary>
public static class AuditOutboxServiceCollectionExtensions
{
    /// <summary>Routes audit snapshots through the outbox instead of direct EF writes.</summary>
    [RegistersServices(typeof(IAuditSnapshotSink))]
    public static IServiceCollection AddPubSoftAuditOutbox<TDbContext>(this IServiceCollection services)
        where TDbContext : PubSoftDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.RemoveAll<IAuditSnapshotSink>();
        services.AddScoped<IAuditSnapshotSink, OutboxAuditSnapshotSink<TDbContext>>();
        return services;
    }
}
