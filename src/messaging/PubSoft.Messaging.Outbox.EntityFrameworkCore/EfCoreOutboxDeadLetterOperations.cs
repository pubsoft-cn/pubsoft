using Microsoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;

namespace PubSoft.Messaging.Outbox.EntityFrameworkCore;

/// <summary>EF implementation of the metadata-first outbox dead-letter operator surface.</summary>
public sealed class EfCoreOutboxDeadLetterOperations<TDbContext>(TDbContext dbContext, TimeProvider? timeProvider = null)
    : IOutboxDeadLetterOperations
    where TDbContext : PubSoftDbContext
{
    private const int MaxTake = 100;
    private const int MaxSkip = 10_000;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<OutboxDeadLetterPage> QueryDeadLettersAsync(
        OutboxDeadLetterQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.OccurredAfter.HasValue && query.OccurredBefore.HasValue && query.OccurredAfter > query.OccurredBefore)
            throw new ArgumentException("OccurredAfter must not be later than OccurredBefore.", nameof(query));
        var take = Math.Clamp(query.Take, 1, MaxTake);
        var skip = Math.Clamp(query.Skip, 0, MaxSkip);

        var messages = Messages(query.IncludeAllTenants)
            .Where(message => message.Status == OutboxMessageStatus.DeadLetter);
        if (!string.IsNullOrWhiteSpace(query.EventType))
            messages = messages.Where(message => message.EventType == query.EventType.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(query.AggregateKey))
            messages = messages.Where(message => message.AggregateKey == query.AggregateKey.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
            messages = messages.Where(message => message.CorrelationId == query.CorrelationId.Trim()); // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
        if (query.OccurredAfter.HasValue)
            messages = messages.Where(message => message.OccurredAt >= query.OccurredAfter.Value);
        if (query.OccurredBefore.HasValue)
            messages = messages.Where(message => message.OccurredAt <= query.OccurredBefore.Value);

        var total = query.IncludeTotalCount
            ? await messages.LongCountAsync(cancellationToken).ConfigureAwait(false)
            : -1;
        var rows = await messages
            .OrderByDescending(message => message.OccurredAt)
            .ThenByDescending(message => message.Id)
            .Skip(skip)
            .Take(take)
            .Select(message => new
            {
                message.Id,
                message.TenantId,
                message.EventType,
                message.TargetModule,
                message.AggregateKey,
                message.CorrelationId,
                message.OccurredAt,
                message.Status,
                message.AttemptCount,
                message.MaxAttempts,
                message.NextAttemptAt,
                message.DeliveredAt,
                message.LastErrorCode,
                message.RequeueCount,
                message.LastRequeuedAt,
                message.LastRequeueReason,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new OutboxDeadLetterPage(rows.Select(message => new OutboxMessageSummary
        {
            Id = message.Id,
            TenantId = message.TenantId,
            EventType = message.EventType,
            TargetModule = message.TargetModule,
            AggregateKey = message.AggregateKey,
            CorrelationId = message.CorrelationId,
            OccurredAt = message.OccurredAt,
            Status = message.Status,
            AttemptCount = message.AttemptCount,
            MaxAttempts = message.MaxAttempts,
            NextAttemptAt = message.NextAttemptAt,
            DeliveredAt = message.DeliveredAt,
            LastErrorCode = message.LastErrorCode,
            RequeueCount = message.RequeueCount,
            LastRequeuedAt = message.LastRequeuedAt,
            LastRequeueReason = message.LastRequeueReason,
        }).ToArray(), total);
    }

    /// <inheritdoc />
    public async Task<OutboxMessageCounts> GetCountsAsync(
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default)
    {
        var rows = await Messages(includeAllTenants)
            .GroupBy(message => message.Status)
            .Select(group => new { Status = group.Key, Count = group.LongCount() })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var counts = new OutboxMessageCounts();
        foreach (var row in rows)
        {
            counts = row.Status switch
            {
                OutboxMessageStatus.Pending => counts with { Pending = row.Count },
                OutboxMessageStatus.Processing => counts with { Processing = row.Count },
                OutboxMessageStatus.RetryScheduled => counts with { RetryScheduled = row.Count },
                OutboxMessageStatus.DeadLetter => counts with { DeadLetter = row.Count },
                OutboxMessageStatus.Delivered => counts with { Delivered = row.Count },
                _ => counts
            };
        }

        return counts;
    }

    /// <inheritdoc />
    public async Task<OutboxMessagePayload?> GetPayloadAsync(
        long messageId,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default)
    {
        ValidateMessageId(messageId);
        var row = await Messages(includeAllTenants)
            .Where(message => message.Id == messageId && message.Status == OutboxMessageStatus.DeadLetter)
            .Select(message => new { message.Id, message.EventType, message.PayloadJson })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : new OutboxMessagePayload(row.Id, row.EventType, row.PayloadJson);
    }

    /// <inheritdoc />
    public async Task<OutboxRequeueResult> RequeueAsync(
        long messageId,
        string reason,
        bool includeAllTenants = false,
        CancellationToken cancellationToken = default)
    {
        ValidateMessageId(messageId);
        ValidateReason(reason);
        var now = _timeProvider.GetUtcNow();
        var messages = Messages(includeAllTenants);
        var updated = await messages
            .Where(message => message.Id == messageId && message.Status == OutboxMessageStatus.DeadLetter)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(message => message.Status, OutboxMessageStatus.Pending)
                .SetProperty(message => message.AttemptCount, 0)
                .SetProperty(message => message.NextAttemptAt, (DateTimeOffset?)null)
                .SetProperty(message => message.LeaseToken, (Guid?)null)
                .SetProperty(message => message.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(message => message.DeliveredAt, (DateTimeOffset?)null)
                .SetProperty(message => message.RequeueCount, message => message.RequeueCount + 1)
                .SetProperty(message => message.LastRequeuedAt, (DateTimeOffset?)now)
                .SetProperty(message => message.LastRequeueReason, reason), cancellationToken)
            .ConfigureAwait(false);
        if (updated == 1)
            return new OutboxRequeueResult(OutboxRequeueOutcome.Requeued);

        var currentStatus = await messages
            .Where(message => message.Id == messageId)
            .Select(message => (OutboxMessageStatus?)message.Status)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return currentStatus.HasValue
            ? new OutboxRequeueResult(OutboxRequeueOutcome.NotDeadLetter, currentStatus.Value)
            : new OutboxRequeueResult(OutboxRequeueOutcome.NotFound);
    }

    private IQueryable<OutboxMessage> Messages(bool includeAllTenants)
    {
        IQueryable<OutboxMessage> query = dbContext.Set<OutboxMessage>().AsNoTracking();
        if (includeAllTenants)
            return query.IgnoreScopeFilters();
        // Do not rely solely on the ambient query filter being present in every host model:
        // operator reads/writes must remain tenant-scoped even when model configuration order
        // prevented the dynamic filter from being attached.
        var tenantId = dbContext.CurrentTenantId;
        return query.Where(message => message.TenantId == tenantId);
    }

    private static void ValidateMessageId(long messageId)
    {
        if (messageId <= 0)
            throw new ArgumentOutOfRangeException(nameof(messageId), "Message ids must be positive Snowflake ids.");
    }

    private static void ValidateReason(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > 256 || reason.Any(char.IsControl))
            throw new ArgumentException("Requeue reasons must be at most 256 non-control characters.", nameof(reason));
    }
}
