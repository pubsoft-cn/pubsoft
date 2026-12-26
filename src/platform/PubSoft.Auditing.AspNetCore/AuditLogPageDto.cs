namespace PubSoft.Auditing.AspNetCore;

/// <summary>Wire shape of the paged list response - mirrors <c>PagedResultDto</c>;
/// <c>totalCount</c> is -1 when the count was skipped.</summary>
public sealed class AuditLogPageDto
{
    /// <summary>Current page items.</summary>
    public required IReadOnlyList<AuditLogItemDto> Items { get; init; }
    /// <summary>Exact total, or -1 when counting was skipped.</summary>
    public long TotalCount { get; init; }
}
