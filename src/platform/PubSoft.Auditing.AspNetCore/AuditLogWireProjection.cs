using PubSoft.Auditing.EntityFrameworkCore;

namespace PubSoft.Auditing.AspNetCore;

/// <summary>Projection from persisted rows to wire shapes - the single place where the
/// sensitive-payload suppression decision is applied.</summary>
internal static class AuditLogWireProjection
{
    public static AuditLogItemDto ToListItem(AuditLogRecord row)
        => new()
        {
            Id = row.Id,
            TenantId = row.TenantId,
            SubjectId = row.SubjectId,
            SubjectName = row.SubjectName,
            IsAdministrator = row.IsAdministrator,
            HttpMethod = row.HttpMethod,
            RequestPath = row.RequestPath,
            EntryPoint = row.EntryPoint,
            OperationName = row.OperationName,
            CorrelationId = row.CorrelationId,
            ClientIp = row.ClientIp,
            UserAgent = row.UserAgent,
            TraceId = row.TraceId,
            StartedAt = row.StartedAt,
            DurationMilliseconds = row.DurationMilliseconds,
            Success = row.Success,
            StatusCode = row.StatusCode,
            FailureCode = row.FailureCode,
            Category = row.Category,
            Action = row.Action,
            TargetType = row.TargetType,
            TargetId = row.TargetId,
            TargetName = row.TargetName,
        };

    public static AuditLogDetailDto ToDetail(AuditLogRecord row, bool exposeSensitivePayloads)
        => new()
        {
            Id = row.Id,
            TenantId = row.TenantId,
            SubjectId = row.SubjectId,
            SubjectName = row.SubjectName,
            IsAdministrator = row.IsAdministrator,
            HttpMethod = row.HttpMethod,
            RequestPath = row.RequestPath,
            EntryPoint = row.EntryPoint,
            OperationName = row.OperationName,
            CorrelationId = row.CorrelationId,
            ClientIp = row.ClientIp,
            UserAgent = row.UserAgent,
            TraceId = row.TraceId,
            StartedAt = row.StartedAt,
            DurationMilliseconds = row.DurationMilliseconds,
            Success = row.Success,
            StatusCode = row.StatusCode,
            FailureCode = row.FailureCode,
            Category = row.Category,
            Action = row.Action,
            TargetType = row.TargetType,
            TargetId = row.TargetId,
            TargetName = row.TargetName,
            Detail = exposeSensitivePayloads ? row.Detail : null,
            RequestBody = exposeSensitivePayloads ? row.RequestBody : null,
            ResponseBody = exposeSensitivePayloads ? row.ResponseBody : null,
            EntityChanges = row.EntityChanges
                .OrderBy(change => change.Id)
                .Select(change => new AuditEntityChangeDto
                {
                    Id = change.Id,
                    EntityType = change.EntityType,
                    EntityId = change.EntityId,
                    Kind = change.Kind,
                    ChangedAt = change.ChangedAt,
                    PropertiesJson = exposeSensitivePayloads ? change.PropertiesJson : null,
                })
                .ToArray(),
        };
}
