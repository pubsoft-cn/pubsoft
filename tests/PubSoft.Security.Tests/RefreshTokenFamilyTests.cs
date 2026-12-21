using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace PubSoft.Security.Tests;

/// <summary>Refresh-token family rotation: rotation chain, reuse detection, revocation.</summary>
public sealed class RefreshTokenFamilyTests
{
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan span) => _now += span;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static (RefreshTokenFamilyService Service, MemoryRefreshTokenFamilyStore Store, ManualClock Clock) Create(RefreshTokenFamilyOptions? options = null)
    {
        var clock = new ManualClock();
        var store = new MemoryRefreshTokenFamilyStore(timeProvider: clock);
        return (new RefreshTokenFamilyService(store, options, clock), store, clock);
    }

    [Fact]
    public async Task IssueThenRotateReturnsSuccessorInSameFamily()
    {
        var (service, _, _) = Create();
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        Assert.StartsWith("rt_", issue.Token);
        Assert.False(string.IsNullOrEmpty(issue.FamilyId));

        var rotated = await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Rotated, rotated.Verdict);
        Assert.Equal(issue.FamilyId, rotated.FamilyId);
        Assert.NotNull(rotated.NewToken);
        Assert.NotEqual(issue.Token, rotated.NewToken);
    }

    [Fact]
    public async Task RotatedChainCanRotateRepeatedly()
    {
        var (service, _, _) = Create();
        var token = (await service.IssueAsync("subject-1", TestContext.Current.CancellationToken)).Token;
        for (var i = 0; i < 5; i++)
        {
            var rotated = await service.RotateAsync(token, TestContext.Current.CancellationToken);
            Assert.Equal(RefreshRotationVerdict.Rotated, rotated.Verdict);
            token = rotated.NewToken!;
        }
    }

    [Fact]
    public async Task ReuseOfConsumedTokenRevokesWholeFamily()
    {
        var (service, _, _) = Create();
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        var rotated = await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Rotated, rotated.Verdict);

        // Attacker replays the already-consumed first token.
        var replay = await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.ReuseDetected, replay.Verdict);
        Assert.Null(replay.NewToken);

        // The legitimate successor is now dead too — whole family revoked.
        var successor = await service.RotateAsync(rotated.NewToken!, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, successor.Verdict);
    }

    [Fact]
    public async Task SaveFailureDuringRotateLeavesOriginalTokenRetryable()
    {
        var (service, store, clock) = Create();
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        var flakyService = new RefreshTokenFamilyService(new FailNextSaveStore(store), null, clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            flakyService.RotateAsync(issue.Token, TestContext.Current.CancellationToken).AsTask());

        var retry = await flakyService.RotateAsync(issue.Token, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Rotated, retry.Verdict);
        Assert.NotNull(retry.NewToken);
        Assert.NotEqual(issue.Token, retry.NewToken);
    }

    [Fact]
    public async Task UnknownAndMalformedTokensFailClosed()
    {
        var (service, _, _) = Create();
        Assert.Equal(RefreshRotationVerdict.Unknown, (await service.RotateAsync("rt_not-a-token", TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.Unknown, (await service.RotateAsync(string.Empty, TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.Unknown, (await service.RotateAsync(new string('x', 513), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task ExpiredTokenRotatesToExpired()
    {
        var (service, _, clock) = Create(new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMinutes(5) });
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(6));

        Assert.Equal(RefreshRotationVerdict.Expired, (await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task FamilyDeadlineCapsRotation()
    {
        var (service, _, clock) = Create(new RefreshTokenFamilyOptions
        {
            TokenLifetime = TimeSpan.FromDays(10),
            FamilyMaxLifetime = TimeSpan.FromDays(20)
        });
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromDays(8));
        var first = await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Rotated, first.Verdict);

        clock.Advance(TimeSpan.FromDays(8)); // day 16; successor expiry capped at day-20 family deadline
        var second = await service.RotateAsync(first.NewToken!, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Rotated, second.Verdict);
        Assert.True(second.NewToken is not null);

        clock.Advance(TimeSpan.FromDays(5)); // day 21 > family max
        var third = await service.RotateAsync(second.NewToken!, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.Expired, third.Verdict);
    }

    [Fact]
    public async Task RevokeFamilyBlocksFurtherRotation()
    {
        var (service, _, _) = Create();
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        await service.RevokeFamilyAsync(issue.FamilyId, TestContext.Current.CancellationToken);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(issue.Token, TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task RevokeSubjectRevokesAllFamiliesButNotOthers()
    {
        var (service, _, _) = Create();
        var a = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        var b = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        var other = await service.IssueAsync("subject-2", TestContext.Current.CancellationToken);

        var revoked = await service.RevokeSubjectAsync("subject-1", TestContext.Current.CancellationToken);
        Assert.Equal(2, revoked);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(a.Token, TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(b.Token, TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(RefreshRotationVerdict.Rotated, (await service.RotateAsync(other.Token, TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task StoreKeepsOnlyTokenHash()
    {
        var (service, store, _) = Create();
        var issue = await service.IssueAsync("subject-1", TestContext.Current.CancellationToken);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(issue.Token)));
        var record = await store.GetByHashAsync(hash, TestContext.Current.CancellationToken);
        Assert.NotNull(record);
        Assert.Equal("subject-1", record.Subject);
        Assert.DoesNotContain(issue.Token, record.TokenHash, StringComparison.Ordinal);
        Assert.Equal(64, record.TokenHash.Length);
    }

    [Fact]
    public async Task MemoryStoreEnforcesCapacity()
    {
        var clock = new ManualClock();
        var store = new MemoryRefreshTokenFamilyStore(maxEntries: 2, timeProvider: clock);
        var service = new RefreshTokenFamilyService(store, null, clock);
        await service.IssueAsync("s1", TestContext.Current.CancellationToken);
        await service.IssueAsync("s2", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync("s3", TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task MemoryStoreSweepsExpiredBeforeFailingCapacity()
    {
        var clock = new ManualClock();
        var store = new MemoryRefreshTokenFamilyStore(maxEntries: 2, timeProvider: clock);
        var service = new RefreshTokenFamilyService(store, new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMinutes(1) }, clock);
        await service.IssueAsync("s1", TestContext.Current.CancellationToken);
        await service.IssueAsync("s2", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(2));
        await service.IssueAsync("s3", TestContext.Current.CancellationToken); // sweep frees capacity
    }

    [Fact]
    public async Task SweepsDropExpiredFamiliesFromSubjectIndex()
    {
        var clock = new ManualClock();
        var store = new MemoryRefreshTokenFamilyStore(maxEntries: 2, timeProvider: clock);
        var service = new RefreshTokenFamilyService(store, new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMinutes(1) }, clock);
        await service.IssueAsync("s1", TestContext.Current.CancellationToken);
        await service.IssueAsync("s1", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(2));
        await service.IssueAsync("s2", TestContext.Current.CancellationToken); // capacity pressure sweeps tokens AND the stale index entries

        Assert.Equal(0, await store.RevokeSubjectAsync("s1", clock.GetUtcNow() + TimeSpan.FromDays(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MemoryStoreRejectsInvalidCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryRefreshTokenFamilyStore(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryRefreshTokenFamilyStore(1_000_001));
    }

    [Fact]
    public void OptionsRejectInvalidBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefreshTokenFamilyService(new MemoryRefreshTokenFamilyStore(), new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => new RefreshTokenFamilyService(new MemoryRefreshTokenFamilyStore(), new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromDays(20), FamilyMaxLifetime = TimeSpan.FromDays(10) }));
    }

    [Fact]
    public async Task ServiceRejectsNullStoreAndBadSubjects()
    {
        Assert.Throws<ArgumentNullException>(() => new RefreshTokenFamilyService(null!));
        var (service, _, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => service.IssueAsync(string.Empty, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => service.IssueAsync(new string('s', 1025), TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public void MemoryRegistrationResolvesStoreAndService()
    {
        var sp = new ServiceCollection().AddPubSoftMemoryRefreshTokenFamily().BuildServiceProvider();
        Assert.IsAssignableFrom<MemoryRefreshTokenFamilyStore>(sp.GetRequiredService<IRefreshTokenFamilyStore>());
        Assert.NotNull(sp.GetRequiredService<RefreshTokenFamilyService>());
    }

    [Fact]
    public void ServiceOnlyRegistrationFailsWithoutStore()
    {
        var sp = new ServiceCollection().AddPubSoftRefreshTokenFamilyService().BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<RefreshTokenFamilyService>());
    }

    [Fact]
    public void ServiceOnlyRegistrationResolvesWithExplicitStore()
    {
        var sp = new ServiceCollection()
            .AddSingleton<IRefreshTokenFamilyStore>(new MemoryRefreshTokenFamilyStore())
            .AddPubSoftRefreshTokenFamilyService()
            .BuildServiceProvider();
        Assert.NotNull(sp.GetRequiredService<RefreshTokenFamilyService>());
    }

    [Fact]
    public async Task CadenceSweepReclaimsExpiredTokens()
    {
        var clock = new ManualClock();
        var store = new MemoryRefreshTokenFamilyStore(timeProvider: clock);
        var expiry = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        await store.SaveAsync(new RefreshTokenFamilyRecord("hash-a", "fam-a", "subject-1", clock.GetUtcNow(), expiry, expiry + TimeSpan.FromDays(1), false), TestContext.Current.CancellationToken);
        await store.SaveAsync(new RefreshTokenFamilyRecord("hash-b", "fam-b", "subject-1", clock.GetUtcNow(), expiry, expiry + TimeSpan.FromDays(1), false), TestContext.Current.CancellationToken);
        Assert.Equal(2, CountTokens(store));

        clock.Advance(TimeSpan.FromMinutes(6)); // expired AND cadence due
        var liveExpiry = clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        await store.SaveAsync(new RefreshTokenFamilyRecord("hash-c", "fam-c", "subject-1", clock.GetUtcNow(), liveExpiry, liveExpiry + TimeSpan.FromDays(1), false), TestContext.Current.CancellationToken);

        Assert.Equal(1, CountTokens(store)); // write-cadence sweep reclaimed residue below capacity
    }

    private static int CountTokens(MemoryRefreshTokenFamilyStore store)
        => ((System.Collections.IDictionary)typeof(MemoryRefreshTokenFamilyStore)
            .GetField("_tokens", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(store)!).Count;

    private sealed class FailNextSaveStore(IRefreshTokenFamilyStore inner) : IRefreshTokenFamilyStore
    {
        private bool _failNextSave = true;

        public ValueTask<RefreshTokenFamilyRecord?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
            => inner.GetByHashAsync(tokenHash, cancellationToken);

        public ValueTask SaveAsync(RefreshTokenFamilyRecord record, CancellationToken cancellationToken = default)
        {
            if (_failNextSave)
            {
                _failNextSave = false;
                throw new InvalidOperationException("Injected refresh-token save failure.");
            }

            return inner.SaveAsync(record, cancellationToken);
        }

        public ValueTask<RefreshConsumeResult> TryConsumeAsync(string tokenHash, CancellationToken cancellationToken = default)
            => inner.TryConsumeAsync(tokenHash, cancellationToken);

        public ValueTask RevokeFamilyAsync(string familyId, DateTimeOffset until, CancellationToken cancellationToken = default)
            => inner.RevokeFamilyAsync(familyId, until, cancellationToken);

        public ValueTask<int> RevokeSubjectAsync(string subject, DateTimeOffset until, CancellationToken cancellationToken = default)
            => inner.RevokeSubjectAsync(subject, until, cancellationToken);
    }
}
