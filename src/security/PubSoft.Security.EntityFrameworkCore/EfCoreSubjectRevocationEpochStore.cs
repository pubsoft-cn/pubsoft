using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.Security.EntityFrameworkCore;

/// <summary>
/// EF-backed <see cref="ISubjectRevocationEpochStore"/> for hosts that need revocation epochs to
/// survive restarts without Redis. Epoch writes are monotone: a backwards write is a no-op because
/// moving the epoch backwards would resurrect already-killed tokens. The update is a conditional
/// compare-and-set at the row level, so concurrent forward writes converge on the later epoch.
/// Expired markers stop matching and linger until <see cref="PruneExpiredAsync"/> runs on the
/// host's schedule. The host DbContext must map the table via
/// <see cref="SecurityStateModelBuilderExtensions.ConfigurePubSoftSecurityState"/>.
/// </summary>
public sealed class EfCoreSubjectRevocationEpochStore<TDbContext> : ISubjectRevocationEpochStore
    where TDbContext : DbContext
{
    private const int MaxSubjectKeyLength = 256;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PubSoft.Core.IIdGenerator _idGenerator;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the store.</summary>
    /// <param name="scopeFactory">Scope factory for per-operation DbContext scopes.</param>
    /// <param name="idGenerator">Snowflake id source for new rows.</param>
    /// <param name="timeProvider">Clock; UTC real time when null.</param>
    public EfCoreSubjectRevocationEpochStore(IServiceScopeFactory scopeFactory, PubSoft.Core.IIdGenerator idGenerator, TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _idGenerator = idGenerator ?? throw new ArgumentNullException(nameof(idGenerator));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async ValueTask SetEpochAsync(string subjectKey, DateTimeOffset epoch, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        if (expiresAt <= epoch)
            throw new ArgumentException("ExpiresAt must be after the epoch - a marker that dies before its epoch revokes nothing.", nameof(expiresAt));

        var now = _timeProvider.GetUtcNow();
        if (expiresAt <= now)
            return;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();

        // conditional compare-and-set: the row only moves forward, so concurrent forward writes
        // converge on the later epoch without a transaction
        var updated = await context.Set<SubjectRevocationEpochRecord>()
            .Where(record => record.SubjectKey == subjectKey && record.Epoch < epoch) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(record => record.Epoch, epoch)
                .SetProperty(record => record.ExpiresAt, expiresAt), cancellationToken)
            .ConfigureAwait(false);
        if (updated > 0)
            return;

        var aheadOrEqual = await context.Set<SubjectRevocationEpochRecord>()
            .AnyAsync(record => record.SubjectKey == subjectKey && record.Epoch >= epoch, cancellationToken) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .ConfigureAwait(false);
        if (aheadOrEqual)
            return; // a row with an equal or later epoch already holds the line - the backwards write is a no-op

        try
        {
            context.Set<SubjectRevocationEpochRecord>().Add(new SubjectRevocationEpochRecord
            {
                Id = _idGenerator.NextId(),
                SubjectKey = subjectKey,
                Epoch = epoch,
                ExpiresAt = expiresAt
            });
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // insert lost the race - the winner's row is already at least as far forward, or a
            // fresh compare-and-set pass moves it forward if the winner's epoch is behind ours
            context.ChangeTracker.Clear();
            await context.Set<SubjectRevocationEpochRecord>()
                .Where(record => record.SubjectKey == subjectKey && record.Epoch < epoch) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(record => record.Epoch, epoch)
                    .SetProperty(record => record.ExpiresAt, expiresAt), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<DateTimeOffset?> GetEpochAsync(string subjectKey, CancellationToken cancellationToken = default)
    {
        CheckKey(subjectKey);
        var now = _timeProvider.GetUtcNow();
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();
        return await context.Set<SubjectRevocationEpochRecord>()
            .Where(record => record.SubjectKey == subjectKey && record.ExpiresAt > now) // pubsoft:exempt PUBSOFT004 "EF Core cannot translate string.Equals with StringComparison - == is the translatable form"
            .Select(record => (DateTimeOffset?)record.Epoch)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes markers whose expiry has passed. Not part of the contract - hosts call
    /// this on their own schedule for retention hygiene.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TDbContext>();
        return await context.Set<SubjectRevocationEpochRecord>()
            .Where(record => record.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static void CheckKey(string subjectKey)
    {
        if (string.IsNullOrEmpty(subjectKey) || subjectKey.Length > MaxSubjectKeyLength)
            throw new ArgumentException("SubjectKey must be non-empty and <=256 characters.", nameof(subjectKey));
    }
}
