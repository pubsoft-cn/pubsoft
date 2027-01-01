using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PubSoft.Auditing.EntityFrameworkCore;

/// <summary>EF audit sink writing request snapshots plus entity changes with Snowflake ids.</summary>
public sealed class EfCoreAuditSnapshotSink<TDbContext>(
    DbContextOptions<TDbContext> options,
    PubSoft.Core.IIdGenerator idGenerator,
    IServiceProvider serviceProvider) : IAuditSnapshotSink
    where TDbContext : DbContext
{
    // Writes go through an isolated context instance built from the same options: SaveChanges
    // on the shared request context would also commit whatever business state the request
    // left tracked - including changes from a request that is now failing.
    /// <inheritdoc />
    public async ValueTask WriteAsync(AuditRequestSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var record = new AuditLogRecord
        {
            Id = idGenerator.NextId(),
            StartedAt = snapshot.Request.StartedAt,
            HttpMethod = Truncate(snapshot.Request.HttpMethod, 16),
            RequestPath = Truncate(snapshot.Request.RequestPath, 2_048),
            EntryPoint = Truncate(snapshot.Request.EntryPoint, 32),
            OperationName = Truncate(snapshot.Request.OperationName, 256),
            CorrelationId = Truncate(snapshot.Request.CorrelationId, 128),
            ClientIp = Truncate(snapshot.Request.ClientIp, 128),
            UserAgent = Truncate(snapshot.Request.UserAgent, 2_048),
            SubjectId = Truncate(snapshot.Request.Actor?.SubjectId, 256),
            SubjectName = Truncate(snapshot.Request.Actor?.DisplayName, 512),
            IsAdministrator = snapshot.Request.Actor?.IsAdministrator,
            Success = snapshot.Success,
            StatusCode = snapshot.StatusCode,
            FailureCode = Truncate(snapshot.FailureCode, 128),
            DurationMilliseconds = Math.Max(0, (long)snapshot.Duration.TotalMilliseconds),
            Category = Truncate(snapshot.Business.Category, 128),
            Action = Truncate(snapshot.Business.Action, 128),
            TargetType = Truncate(snapshot.Business.TargetType, 256),
            TargetId = Truncate(snapshot.Business.TargetId, 256),
            TargetName = Truncate(snapshot.Business.TargetName, 512),
            Detail = Truncate(snapshot.Business.Detail, 16_384),
            TraceId = Truncate(snapshot.Request.TraceId, 64),
            RequestBody = Truncate(snapshot.RequestBody, 16_384),
            ResponseBody = Truncate(snapshot.ResponseBody, 16_384)
        };

        foreach (var change in snapshot.Changes)
        {
            record.EntityChanges.Add(new AuditEntityChangeRecord
            {
                Id = idGenerator.NextId(),
                EntityType = Truncate(change.EntityType, 256)!,
                EntityId = Truncate(change.EntityId, 512)!,
                Kind = change.Kind,
                ChangedAt = change.ChangedAt,
                PropertiesJson = JsonSerializer.Serialize(change.Properties)
            });
        }

        await using var isolated = CreateIsolatedContext(options);
        isolated.Set<AuditLogRecord>().Add(record);
        await isolated.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private TDbContext CreateIsolatedContext(DbContextOptions<TDbContext> options)
    {
        // The isolated instance shares the same database but not the request's change tracker.
        // ActivatorUtilities resolves ambient constructor dependencies (tenant/member scope
        // contexts) from the current scope, so the isolated context stays correctly scoped.
        return Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<TDbContext>(serviceProvider, options);
    }
    /// <summary>Truncates overlong fields to the column cap -- better a truncated trail than dropping the whole audit record.</summary>
    private static string? Truncate(string? value, int maxLength)
        => value is null || value.Length <= maxLength ? value : value[..maxLength];
}
