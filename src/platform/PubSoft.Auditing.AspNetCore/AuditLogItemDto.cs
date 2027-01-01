namespace PubSoft.Auditing.AspNetCore;

/// <summary>
/// Wire shape of one audit log row in list responses. Null fields are omitted from the JSON
/// rather than emitted as null. Field semantics mirror <c>AuditLogRecord</c> one-to-one; the
/// sensitive payload captures (<c>detail</c>, <c>requestBody</c>, <c>responseBody</c>) and the
/// entity changes are only part of the detail shape.
/// </summary>
public class AuditLogItemDto
{
    /// <summary>Snowflake row id.</summary>
    public long Id { get; init; }
    /// <summary>Tenant partition; absent for host-scope rows.</summary>
    public long? TenantId { get; init; }
    /// <summary>Acting subject id.</summary>
    public string? SubjectId { get; init; }
    /// <summary>Acting subject display name.</summary>
    public string? SubjectName { get; init; }
    /// <summary>Whether the actor held admin scope.</summary>
    public bool? IsAdministrator { get; init; }
    /// <summary>HTTP method, when HTTP-sourced.</summary>
    public string? HttpMethod { get; init; }
    /// <summary>Request path.</summary>
    public string? RequestPath { get; init; }
    /// <summary>Entrypoint kind when recorded.</summary>
    public string? EntryPoint { get; init; }
    /// <summary>Stable operation name when recorded.</summary>
    public string? OperationName { get; init; }
    /// <summary>Opaque upstream correlation id when recorded.</summary>
    public string? CorrelationId { get; init; }
    /// <summary>Client IP.</summary>
    public string? ClientIp { get; init; }
    /// <summary>User agent header.</summary>
    public string? UserAgent { get; init; }
    /// <summary>W3C trace id - join key into distributed tracing.</summary>
    public string? TraceId { get; init; }
    /// <summary>Request/action start timestamp.</summary>
    public DateTimeOffset StartedAt { get; init; }
    /// <summary>Elapsed milliseconds.</summary>
    public long DurationMilliseconds { get; init; }
    /// <summary>Whether the action succeeded.</summary>
    public bool Success { get; init; }
    /// <summary>Result status code.</summary>
    public int StatusCode { get; init; }
    /// <summary>Machine failure code on error.</summary>
    public string? FailureCode { get; init; }
    /// <summary>Audit category.</summary>
    public string? Category { get; init; }
    /// <summary>Logical action name.</summary>
    public string? Action { get; init; }
    /// <summary>Target entity type.</summary>
    public string? TargetType { get; init; }
    /// <summary>Target entity id.</summary>
    public string? TargetId { get; init; }
    /// <summary>Target display name.</summary>
    public string? TargetName { get; init; }
}
