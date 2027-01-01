namespace PubSoft.Auditing;

/// <summary>Request or operation facts captured at unit-of-work start.</summary>
/// <param name="StartedAt">Request/operation start time.</param>
/// <param name="HttpMethod">HTTP verb when HTTP-sourced; null for non-HTTP operations.</param>
/// <param name="RequestPath">HTTP request path when HTTP-sourced; null for non-HTTP operations.</param>
/// <param name="ClientIp">Client IP.</param>
/// <param name="UserAgent">Client user agent.</param>
/// <param name="Actor">Acting subject.</param>
/// <param name="TraceId">W3C trace id correlating this row with distributed tracing and CDC event streams.</param>
public sealed record AuditRequestContext(
    DateTimeOffset StartedAt,
    string? HttpMethod,
    string? RequestPath,
    string? ClientIp = null,
    string? UserAgent = null,
    AuditActorContext? Actor = null,
    string? TraceId = null)
{
    /// <summary>Entrypoint kind (for example <c>http</c>, <c>message</c>, <c>job</c>, or <c>cli</c>); null for legacy/manual rows.</summary>
    public string? EntryPoint { get; init; }
    /// <summary>Stable low-cardinality operation name (route template, consumer operation, job name); null when unknown.</summary>
    public string? OperationName { get; init; }
    /// <summary>Opaque upstream correlation id. Unlike <see cref="TraceId"/>, this is not required to be a W3C trace id.</summary>
    public string? CorrelationId { get; init; }
}
