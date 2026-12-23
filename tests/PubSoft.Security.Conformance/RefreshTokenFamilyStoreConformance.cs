using Xunit;

namespace PubSoft.Security.Conformance;

/// <summary>
/// Conformance suite for the <see cref="IRefreshTokenFamilyStore"/> semantic contract - the
/// rotation-family store whose atomic consume is, in the interface's own words, the whole
/// security model. Inherit and implement <see cref="TryCreateStore"/> to run every case.
/// </summary>
/// <remarks>
/// The contract under test: miss-as-null, roundtrip fidelity, the single-flip consume with its
/// no-enumeration-oracle shape (unknown hashes report AlreadyConsumed, never a distinct outcome),
/// revocation winning over consumption, degenerate revocation inputs being complete no-ops, and
/// subject-wide revocation counting. Token hashes/family ids are unique per case, so cases share
/// backends safely without cleanup. Timestamp roundtrips are pinned at millisecond precision -
/// serialized implementations may quantize. Expiry is contract, not implementation detail:
/// saves with past expiries are rejected at the boundary, and an expired token must never be
/// consumable - the consume outcome for one is AlreadyConsumed (the reuse-detection direction),
/// because Consumed would let rotation proceed on a token whose time has run out.
/// </remarks>
public abstract class RefreshTokenFamilyStoreConformance
{
    /// <summary>
    /// Creates the store under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract IRefreshTokenFamilyStore? TryCreateStore();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private IRefreshTokenFamilyStore RequireStore()
    {
        var store = TryCreateStore();
        Assert.SkipWhen(store is null, "The family-store backend is not available in this environment.");
        return store!;
    }

    private static string Hash() => Guid.NewGuid().ToString("N");

    private static string Family() => Guid.NewGuid().ToString("N")[..16];

    // Timestamps are truncated to milliseconds: serialized implementations may quantize to
    // millisecond precision, so the contract pins nothing finer.
    private static RefreshTokenFamilyRecord Record(string hash, string familyId, string subject)
        => new(
            hash,
            familyId,
            subject,
            new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero),
            TruncateToMilliseconds(DateTimeOffset.UtcNow.AddHours(1)),
            TruncateToMilliseconds(DateTimeOffset.UtcNow.AddDays(7)),
            false);

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value)
        => DateTimeOffset.FromUnixTimeMilliseconds(value.ToUnixTimeMilliseconds());

    [Fact]
    public async Task GetByHash_UnknownReturnsNull()
    {
        var store = RequireStore();

        Assert.Null(await store.GetByHashAsync(Hash(), Cancellation));
    }

    [Fact]
    public async Task Save_ThenGetByHashRoundtrips()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");

        await store.SaveAsync(record, Cancellation);
        var restored = await store.GetByHashAsync(record.TokenHash, Cancellation);

        Assert.NotNull(restored);
        Assert.Equal(record.TokenHash, restored!.TokenHash);
        Assert.Equal(record.FamilyId, restored.FamilyId);
        Assert.Equal(record.Subject, restored.Subject);
        Assert.Equal(record.IssuedAt, restored.IssuedAt);
        Assert.Equal(record.TokenExpiresAt, restored.TokenExpiresAt);
        Assert.Equal(record.FamilyExpiresAt, restored.FamilyExpiresAt);
        Assert.False(restored.Consumed);
    }

    [Fact]
    public async Task TryConsume_FreshTokenConsumes()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);

        Assert.Equal(RefreshConsumeResult.Consumed, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task TryConsume_ReplayReturnsAlreadyConsumed()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);

        Assert.Equal(RefreshConsumeResult.Consumed, await store.TryConsumeAsync(record.TokenHash, Cancellation));
        Assert.Equal(RefreshConsumeResult.AlreadyConsumed, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task TryConsume_UnknownHashReturnsAlreadyConsumed()
    {
        var store = RequireStore();

        // The reuse signal and the never-existed case must be indistinguishable - a distinct
        // "unknown" outcome would be an enumeration oracle for valid token hashes.
        Assert.Equal(RefreshConsumeResult.AlreadyConsumed, await store.TryConsumeAsync(Hash(), Cancellation));
    }

    [Fact]
    public async Task TryConsume_ConcurrentConsumersExactlyOneWins()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);

        // The rotation security model stands on this atomicity: a lost race lets a leaked token
        // rotate twice, and both the attacker and the victim hold valid chains.
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 32).Select(async _ =>
        {
            await Task.Yield();
            return await store.TryConsumeAsync(record.TokenHash, Cancellation).AsTask();
        }));

        Assert.Equal(1, outcomes.Count(static outcome => outcome == RefreshConsumeResult.Consumed));
        Assert.All(outcomes.Where(static outcome => outcome != RefreshConsumeResult.Consumed),
            outcome => Assert.Equal(RefreshConsumeResult.AlreadyConsumed, outcome));
    }

    [Fact]
    public async Task ConsumedState_IsVisibleInGetByHash()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);
        await store.TryConsumeAsync(record.TokenHash, Cancellation);

        var restored = await store.GetByHashAsync(record.TokenHash, Cancellation);
        Assert.NotNull(restored);
        Assert.True(restored!.Consumed);
    }

    [Fact]
    public async Task RevokeFamily_ThenConsumeReturnsFamilyRevoked()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);

        await store.RevokeFamilyAsync(record.FamilyId, DateTimeOffset.UtcNow.AddDays(8), Cancellation);

        // Even a never-consumed token must lose: revocation wins over consumption state.
        Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task RevokeFamily_PastUntilIsNoOp()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a");
        await store.SaveAsync(record, Cancellation);

        await store.RevokeFamilyAsync(record.FamilyId, DateTimeOffset.UtcNow.AddSeconds(-1), Cancellation);

        Assert.Equal(RefreshConsumeResult.Consumed, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task RevokeSubject_RevokesEveryFamilyOfTheSubject()
    {
        var store = RequireStore();
        var subject = $"sub-{Guid.NewGuid():N}";
        var first = Record(Hash(), Family(), subject);
        var second = Record(Hash(), Family(), subject);
        var other = Record(Hash(), Family(), $"sub-{Guid.NewGuid():N}");
        await store.SaveAsync(first, Cancellation);
        await store.SaveAsync(second, Cancellation);
        await store.SaveAsync(other, Cancellation);

        var revoked = await store.RevokeSubjectAsync(subject, DateTimeOffset.UtcNow.AddDays(8), Cancellation);

        Assert.Equal(2, revoked);
        Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(first.TokenHash, Cancellation));
        Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(second.TokenHash, Cancellation));
        Assert.Equal(RefreshConsumeResult.Consumed, await store.TryConsumeAsync(other.TokenHash, Cancellation));
    }

    [Fact]
    public async Task RevokeSubject_UnknownSubjectReturnsZero()
    {
        var store = RequireStore();

        Assert.Equal(0, await store.RevokeSubjectAsync($"sub-{Guid.NewGuid():N}", DateTimeOffset.UtcNow.AddDays(8), Cancellation));
    }

    [Fact]
    public async Task RevokeSubject_PastUntilDoesNotRevokeNorDestroyFutureRevocability()
    {
        var store = RequireStore();
        var subject = $"sub-{Guid.NewGuid():N}";
        var record = Record(Hash(), Family(), subject);
        await store.SaveAsync(record, Cancellation);

        // A degenerate past-deadline call must be a complete no-op. If it mutates bookkeeping
        // without revoking, a later legitimate revocation can silently lose the family - the
        // exact failure this case pins.
        Assert.Equal(0, await store.RevokeSubjectAsync(subject, DateTimeOffset.UtcNow.AddSeconds(-1), Cancellation));

        Assert.Equal(1, await store.RevokeSubjectAsync(subject, DateTimeOffset.UtcNow.AddDays(8), Cancellation));
        Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task Save_PastExpiryIsRejected()
    {
        var store = RequireStore();
        var expiredToken = Record(Hash(), Family(), "subject-a") with
        {
            TokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1),
        };
        var expiredFamily = Record(Hash(), Family(), "subject-a") with
        {
            FamilyExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1),
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(expiredToken, Cancellation).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(expiredFamily, Cancellation).AsTask());
    }

    [Fact]
    public async Task TryConsume_ExpiredTokenIsNotRotatable()
    {
        var store = RequireStore();
        var record = Record(Hash(), Family(), "subject-a") with
        {
            TokenExpiresAt = TruncateToMilliseconds(DateTimeOffset.UtcNow.AddMilliseconds(400)),
        };
        await store.SaveAsync(record, Cancellation);

        // Wait past the token expiry with a wide margin, then consume. The outcome must be the
        // reuse-detection direction: an implementation that answers Consumed here would rotate
        // a token whose time has run out. Application layers pre-validate expiry, so this path
        // is defense in depth - and depth only counts if every layer holds on its own.
        await Task.Delay(TimeSpan.FromMilliseconds(1200), Cancellation);

        Assert.Equal(RefreshConsumeResult.AlreadyConsumed, await store.TryConsumeAsync(record.TokenHash, Cancellation));
    }

    [Fact]
    public async Task Validation_NullRecordRejected()
    {
        var store = RequireStore();

        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => store.SaveAsync(null!, Cancellation).AsTask());
    }
}
