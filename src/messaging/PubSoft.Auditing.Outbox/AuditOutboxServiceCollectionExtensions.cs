using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Auditing;
using PubSoft.Auditing.Outbox;
using PubSoft.Core;
using PubSoft.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Audit-to-outbox forwarding registration.</summary>
public static class AuditOutboxServiceCollectionExtensions
{
    /// <summary>
    /// Routes audit snapshots through the outbox instead of direct EF writes. This is forwarding only:
    /// no built-in consumer or final audit-table persister is registered, so composition checks can see
    /// <see cref="IAuditSnapshotSink"/> even when audit rows will never be written. Hosts choosing this
    /// sink must consume <c>pubsoft.auditing.snapshot.v1</c> idempotently or use direct EF audit persistence instead.
    /// </summary>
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
