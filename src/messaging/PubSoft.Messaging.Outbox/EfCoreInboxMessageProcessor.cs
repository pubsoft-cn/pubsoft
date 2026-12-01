using System.Data;
using Microsoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;

namespace PubSoft.Messaging.Outbox;


/// <summary>EF-backed inbox dedup: unique-key admission on (TenantKey, ConsumerName, MessageId) then handler then receipt.</summary>
public sealed class EfCoreInboxMessageProcessor<TDbContext> : IInboxMessageProcessor
    where TDbContext : PubSoftDbContext
{
    private readonly TDbContext _dbContext;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    /// <summary>Creates the processor.</summary>
    public EfCoreInboxMessageProcessor(TDbContext dbContext, TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<bool> ProcessOnceAsync(
        string consumerName,
        long messageId,
        Func<CancellationToken, Task> handler,
        CancellationToken cancellationToken = default)
    {
        ValidateConsumerName(consumerName);
        ArgumentNullException.ThrowIfNull(handler);
        if (messageId <= 0)
            throw new ArgumentException("Message ids must be positive Snowflake ids.", nameof(messageId));
        cancellationToken.ThrowIfCancellationRequested();
        if (_dbContext.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Inbox processing requires a DbContext with no pending changes.");

        var tenantId = _dbContext.CurrentTenantId;
        var tenantKey = tenantId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "host";
        var receipts = _dbContext.Set<InboxReceipt>();
        if (await receipts.AnyAsync(receipt => receipt.TenantKey == tenantKey // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
                && receipt.ConsumerName == consumerName // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
                && receipt.MessageId == messageId, cancellationToken).ConfigureAwait(false)
            )
            return false;

        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        var receipt = new InboxReceipt(tenantId, consumerName, messageId, _timeProvider.GetUtcNow());
        receipts.Add(receipt);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            _dbContext.ChangeTracker.Clear();
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
            if (await receipts.AnyAsync(existing => existing.TenantKey == tenantKey // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
                    && existing.ConsumerName == consumerName // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
                    && existing.MessageId == messageId, cancellationToken).ConfigureAwait(false)
                )
                return false;

            throw;
        }

        try
        {
            await handler(cancellationToken).ConfigureAwait(false);
            // The receipt row doubles as the dedup admission token, so it is inserted before
            // the handler runs - but ProcessedAt must mean completion: the retention cleanup
            // measures the dedup window from it, and admission-time stamping silently shortens
            // that window by the handler's duration. Stamp completion inside the same transaction.
            _dbContext.Entry(receipt).Property(nameof(InboxReceipt.ProcessedAt)).CurrentValue = _timeProvider.GetUtcNow();
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            _dbContext.ChangeTracker.Clear();
            throw;
        }
    }

    private static void ValidateConsumerName(string consumerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        if (consumerName.Length > 128 || consumerName.Any(char.IsControl))
            throw new ArgumentException("Consumer names must be at most 128 non-control characters.", nameof(consumerName));
    }
}
