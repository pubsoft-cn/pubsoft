using Microsoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;

namespace PubSoft.Messaging.Outbox.EntityFrameworkCore;

/// <summary>Read-side durable watermark query over committed <see cref="InboxReceipt"/> rows.</summary>
public sealed class EfCoreInboxConsumerStatusQuery<TDbContext>(TDbContext dbContext)
    where TDbContext : PubSoftDbContext
{
    /// <summary>
    /// Returns one watermark per tenant partition visible to the current scope. Without
    /// <paramref name="includeAllTenants"/> the normal tenant query filter is authoritative: a tenant
    /// scope sees only itself and a host scope sees the host partition. The explicit cross-tenant
    /// opt-in strips the tenant scope filter and groups all partitions. Missing consumers return an
    /// empty list rather than a synthetic zero watermark.
    /// </summary>
    public async Task<IReadOnlyList<InboxConsumerWatermark>> GetWatermarksAsync(
        string consumerName,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default)
    {
        ValidateConsumerName(consumerName);
        IQueryable<InboxReceipt> query = dbContext.Set<InboxReceipt>().AsNoTracking();
        if (includeAllTenants)
            query = query.IgnoreScopeFilters();
        else
        {
            var tenantId = dbContext.CurrentTenantId;
            query = query.Where(receipt => receipt.TenantId == tenantId);
        }

        var rows = await query
            .Where(receipt => receipt.ConsumerName == consumerName) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .GroupBy(receipt => receipt.TenantId)
            .Select(group => new
            {
                TenantId = group.Key,
                ProcessedCount = group.LongCount(),
                LastProcessedAtUtc = group.Max(receipt => receipt.ProcessedAt)
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .Select(row => new InboxConsumerWatermark(
                consumerName,
                row.TenantId,
                row.ProcessedCount,
                row.LastProcessedAtUtc))
            .ToArray();
    }

    private static void ValidateConsumerName(string consumerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        if (consumerName.Length > 128 || consumerName.Any(char.IsControl))
            throw new ArgumentException("Consumer names must be at most 128 non-control characters.", nameof(consumerName));
    }
}
