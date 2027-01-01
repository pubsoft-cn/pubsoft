namespace PubSoft.Auditing.EntityFrameworkCore;

/// <summary>Filter object for <c>AuditLogQueryService.GetListAsync</c> - the binary-stable
/// extensible query shape. New filters arrive as properties here rather than new optional
/// parameters on the method, so adding query dimensions never breaks compiled consumers.
/// Settable properties keep the type friendly to ASP.NET Core query-string model binding.</summary>
public sealed class AuditLogQueryFilter
{
    /// <summary>Rows whose entity changes include this entity type.</summary>
    public string? EntityType { get; set; }
    /// <summary>Rows whose entity changes include at least one change of this kind -
    /// the change-type dimension operation-audit UIs filter by (created vs updated vs deleted).</summary>
    public PubSoft.Auditing.AuditChangeKind? ChangeKind { get; set; }
    /// <summary>Rows attributed to this subject.</summary>
    public string? SubjectId { get; set; }
    /// <summary>Success-state filter; null matches both.</summary>
    public bool? Success { get; set; }
    /// <summary>Rows started at or after this instant.</summary>
    public DateTimeOffset? StartedAfter { get; set; }
    /// <summary>Rows started at or before this instant.</summary>
    public DateTimeOffset? StartedBefore { get; set; }
    /// <summary>Audit category filter.</summary>
    public string? Category { get; set; }
    /// <summary>Logical action filter.</summary>
    public string? Action { get; set; }
    /// <summary>Target entity type filter.</summary>
    public string? TargetType { get; set; }
    /// <summary>W3C trace id - the join key back into distributed tracing.</summary>
    public string? TraceId { get; set; }
    /// <summary>Exact entrypoint-kind filter (for example http/message/job/cli).</summary>
    public string? EntryPoint { get; set; }
    /// <summary>Exact operation-name filter.</summary>
    public string? OperationName { get; set; }
    /// <summary>Exact opaque upstream correlation id filter.</summary>
    public string? CorrelationId { get; set; }
    /// <summary>Free-text match across path, target name and detail; shape governed by
    /// <see cref="KeywordMatch"/>.</summary>
    public string? Keyword { get; set; }
    /// <summary>Exact HTTP method filter (operation-audit UIs filter by endpoint constantly).
    /// Matched case-insensitively against the stored uppercase verb.</summary>
    public string? HttpMethod { get; set; }
    /// <summary>Path prefix filter - indexable, the high-frequency shape for per-endpoint
    /// audit review.</summary>
    public string? PathPrefix { get; set; }
    /// <summary>Rows to skip; clamped to <c>AuditLogQueryService.MaxSkip</c>.</summary>
    public int Skip { get; set; }
    /// <summary>Page size; clamped to 1..100, default 20.</summary>
    public int Take { get; set; } = 20;
    /// <summary>Explicit opt-in to the platform-level cross-tenant read.</summary>
    public bool IncludeAllTenants { get; set; }
    /// <summary>When false the exact count is skipped and TotalCount reports -1.</summary>
    public bool IncludeTotalCount { get; set; } = true;
    /// <summary>Substring (unindexable) or prefix (indexable) keyword matching.</summary>
    public AuditKeywordMatch KeywordMatch { get; set; } = AuditKeywordMatch.Substring;
    /// <summary>Whether the keyword filter also searches the free-form <c>Detail</c> payload.
    /// Detail can carry sensitive capture content: a caller allowed to read row metadata but not
    /// payloads would otherwise hold a boolean extraction oracle - one probe per guess. HTTP
    /// endpoint surfaces suppressing payloads pass false here; direct consumers keep the
    /// capable default.</summary>
    public bool KeywordIncludeDetail { get; set; } = true;
}
