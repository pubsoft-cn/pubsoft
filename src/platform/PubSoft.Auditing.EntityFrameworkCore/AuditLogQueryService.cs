using Microsoft.EntityFrameworkCore;
using PubSoft.Core;
using PubSoft.EntityFrameworkCore;

namespace PubSoft.Auditing.EntityFrameworkCore;

/// <summary>Read-side query service over persisted <see cref="AuditLogRecord"/> rows -- migration surface for the legacy AuditLogAppService.</summary>
public class AuditLogQueryService<TDbContext>(TDbContext dbContext) where TDbContext : PubSoftDbContext
{
    /// <summary>Upper bound for <c>skip</c> - deep offset paging is clamped rather than served.</summary>
    public const int MaxSkip = 10_000;

    /// <summary>Paged audit-log query; tenant-scoped to the ambient context. When no tenant
    /// context is present the query returns empty unless the caller explicitly opts into the
    /// platform-level cross-tenant read. Ordering is stable: <c>StartedAt</c> descending with
    /// <c>Id</c> as the tiebreak. Pass <paramref name="includeTotalCount"/> false to skip the
    /// exact count - <see cref="PagedResultDto{T}.TotalCount"/> then reports -1. The
    /// <paramref name="keyword"/> filter defaults to an unindexable substring match; pass
    /// <see cref="AuditKeywordMatch.Prefix"/> to keep the columns indexable.</summary>
    public Task<PagedResultDto<AuditLogRecord>> GetListAsync(
        string? entityType = null,
        string? subjectId = null,
        bool? success = null,
        DateTimeOffset? startedAfter = null,
        DateTimeOffset? startedBefore = null,
        string? category = null,
        string? action = null,
        string? targetType = null,
        string? traceId = null,
        string? keyword = null,
        int skip = 0,
        int take = 20,
        bool includeAllTenants = false,
        bool includeTotalCount = true,
        AuditKeywordMatch keywordMatch = AuditKeywordMatch.Substring,
        CancellationToken cancellationToken = default)
        => GetListAsync(new AuditLogQueryFilter
        {
            EntityType = entityType,
            SubjectId = subjectId,
            Success = success,
            StartedAfter = startedAfter,
            StartedBefore = startedBefore,
            Category = category,
            Action = action,
            TargetType = targetType,
            TraceId = traceId,
            Keyword = keyword,
            Skip = skip,
            Take = take,
            IncludeAllTenants = includeAllTenants,
            IncludeTotalCount = includeTotalCount,
            KeywordMatch = keywordMatch
        }, cancellationToken);

    /// <summary>Filter-object form of the paged query - the extensible shape. New filters arrive
    /// as properties on <see cref="AuditLogQueryFilter"/> rather than new optional parameters here,
    /// so this signature stays binary-stable as the query surface grows. Adds
    /// <see cref="AuditLogQueryFilter.HttpMethod"/> and <see cref="AuditLogQueryFilter.PathPrefix"/>
    /// filtering beyond the legacy parameter list.</summary>
    public async Task<PagedResultDto<AuditLogRecord>> GetListAsync(
        AuditLogQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var take = Math.Clamp(filter.Take, 1, 100);
        var skip = Math.Clamp(filter.Skip, 0, MaxSkip);

        var q = dbContext.Set<AuditLogRecord>().AsNoTracking();
        var tid = dbContext.CurrentTenantId;
        // Fail-closed: a missing tenant context is NOT proof of platform-admin rights.
        // Cross-tenant reads require the explicit includeAllTenants opt-in.
        if (tid.HasValue) q = q.Where(a => a.TenantId == tid);
        else if (filter.IncludeAllTenants) q = q.IgnoreScopeFilters();
        else return new PagedResultDto<AuditLogRecord> { Items = [], TotalCount = 0 };

        if (!string.IsNullOrWhiteSpace(filter.EntityType))
            q = q.Where(a => a.EntityChanges.Any(e => e.EntityType == filter.EntityType.Trim())); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (filter.ChangeKind.HasValue)
            q = q.Where(a => a.EntityChanges.Any(e => e.Kind == filter.ChangeKind.Value));
        if (!string.IsNullOrWhiteSpace(filter.SubjectId))
            q = q.Where(a => a.SubjectId == filter.SubjectId.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (filter.Success.HasValue)
            q = q.Where(a => a.Success == filter.Success.Value);
        if (filter.StartedAfter.HasValue)
            q = q.Where(a => a.StartedAt >= filter.StartedAfter.Value);
        if (filter.StartedBefore.HasValue)
            q = q.Where(a => a.StartedAt <= filter.StartedBefore.Value);
        if (!string.IsNullOrWhiteSpace(filter.Category))
            q = q.Where(a => a.Category == filter.Category.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.Action))
            q = q.Where(a => a.Action == filter.Action.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.TargetType))
            q = q.Where(a => a.TargetType == filter.TargetType.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.TraceId))
            q = q.Where(a => a.TraceId == filter.TraceId.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.EntryPoint))
            q = q.Where(a => a.EntryPoint == filter.EntryPoint.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.OperationName))
            q = q.Where(a => a.OperationName == filter.OperationName.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.CorrelationId))
            q = q.Where(a => a.CorrelationId == filter.CorrelationId.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.HttpMethod))
            q = q.Where(a => a.HttpMethod == filter.HttpMethod.Trim().ToUpperInvariant()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(filter.PathPrefix))
        {
            var prefix = filter.PathPrefix.Trim();
            q = q.Where(a => a.RequestPath != null && a.RequestPath.StartsWith(prefix));
        }
        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim();
            var includeDetail = filter.KeywordIncludeDetail;
            q = filter.KeywordMatch == AuditKeywordMatch.Prefix
                ? q.Where(a => (a.RequestPath != null && a.RequestPath.StartsWith(kw))
                    || (a.TargetName != null && a.TargetName.StartsWith(kw))
                    || (includeDetail && a.Detail != null && a.Detail.StartsWith(kw)))
                : q.Where(a => (a.RequestPath != null && a.RequestPath.Contains(kw))
                    || (a.TargetName != null && a.TargetName.Contains(kw))
                    || (includeDetail && a.Detail != null && a.Detail.Contains(kw)));
        }

        var total = filter.IncludeTotalCount
            ? await q.CountAsync(cancellationToken).ConfigureAwait(false)
            : -1;
        var items = await q.OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PagedResultDto<AuditLogRecord> { Items = items, TotalCount = total };
    }

    /// <summary>Single-row detail fetch including entity changes, under the same tenant fail-closed
    /// discipline as the list query: scoped to the ambient tenant when one is present, empty (null)
    /// without a tenant context unless <paramref name="includeAllTenants"/> explicitly opts into the
    /// platform-level cross-tenant read. A cross-tenant hit is indistinguishable from a missing row -
    /// the endpoint layer can therefore answer 404 without leaking existence across tenants.</summary>
    public async Task<AuditLogRecord?> GetAsync(
        long id,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default)
    {
        var q = dbContext.Set<AuditLogRecord>().AsNoTracking()
            .Where(a => a.Id == id);
        var tid = dbContext.CurrentTenantId;
        if (tid.HasValue) q = q.Where(a => a.TenantId == tid);
        else if (includeAllTenants) q = q.IgnoreScopeFilters();
        else return null;

        return await q.Include(a => a.EntityChanges)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}
