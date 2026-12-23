using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;

namespace PubSoft.Auditing.Outbox;


/// <summary><see cref="IAuditSnapshotSink"/> that publishes snapshots as outbox events.</summary>
public sealed class OutboxAuditSnapshotSink<TDbContext>(
    DbContextOptions<TDbContext> options,
    IServiceProvider serviceProvider) : IAuditSnapshotSink
    where TDbContext : PubSoftDbContext
{
    /// <summary>Outbox target module name.</summary>
    public const string TargetModule = "PubSoft.Auditing";

    /// <summary>Stable versioned outbox contract key for audit snapshot events.</summary>
    public const string SnapshotEventType = "pubsoft.auditing.snapshot.v1";

    // Writes go through an isolated context instance built from the same options: staging the
    // outbox row in the shared request context and calling SaveChanges there would also commit
    // whatever business state the request left tracked - including changes from a request that
    // is now failing. Audit-outbox rows are independent records (they do not share the business
    // transaction), so isolation is the correct semantic here.
    /// <inheritdoc />
    public async ValueTask WriteAsync(
        AuditRequestSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // The isolated instance shares the same database but not the request's change tracker.
        // ActivatorUtilities resolves ambient constructor dependencies (tenant/member scope
        // contexts) from the current scope, so the isolated context stays correctly scoped.
        await using var isolated = ActivatorUtilities.CreateInstance<TDbContext>(serviceProvider, options);
        // The publisher is constructed over the isolated context rather than resolved from DI:
        // a scoped publisher instance would be bound to the shared request context and reintroduce
        // the commit coupling. DI-registered dependencies (id generator, options, event
        // serializer, time provider) still flow through ActivatorUtilities.
        var publisher = ActivatorUtilities.CreateInstance<EfCoreOutboxPublisher<TDbContext>>(
            serviceProvider, isolated);
        await publisher.PublishAsync(
                new AuditSnapshotOutboxEvent(1, snapshot),
                targetModule: TargetModule,
                eventType: SnapshotEventType,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await isolated.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
