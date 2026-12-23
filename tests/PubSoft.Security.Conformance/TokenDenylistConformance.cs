using Xunit;

namespace PubSoft.Security.Conformance;

/// <summary>
/// Conformance suite for the <see cref="ITokenDenylist"/> semantic contract. Inherit and implement
/// <see cref="TryCreateDenylist"/> to run every case against an implementation.
/// </summary>
/// <remarks>
/// The contract under test: undenied-as-false, deny visibility, already-expired entries being
/// no-ops, expiry enforcement, re-deny overwrite semantics, and validation. Token ids are unique
/// per case, so cases share backends safely without cleanup. The denylist is the security source
/// of truth for revocation - a divergence here is a security incident, not a nuisance.
/// </remarks>
public abstract class TokenDenylistConformance
{
    /// <summary>
    /// Creates the denylist under test, or returns null when the backend is not available in this
    /// environment (the case skips). A configured-but-unreachable backend must throw instead - an
    /// outage is a failure, not a skip.
    /// </summary>
    protected abstract ITokenDenylist? TryCreateDenylist();

    /// <summary>Extra wait beyond entry expiry, giving the implementation's expiry granularity room.</summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(400);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ITokenDenylist RequireDenylist()
    {
        var denylist = TryCreateDenylist();
        Assert.SkipWhen(denylist is null, "The denylist backend is not available in this environment.");
        return denylist!;
    }

    private static string TokenId() => $"conf-{Guid.NewGuid():N}";

    private static TokenDenyEntry Entry(string tokenId, TimeSpan lifetime, string? subject = "subject")
        => new(tokenId, subject, DateTimeOffset.UtcNow.Add(lifetime), "test");

    [Fact]
    public async Task NeverDenied_ReturnsFalse()
    {
        var denylist = RequireDenylist();

        Assert.False(await denylist.IsDeniedAsync(TokenId(), Cancellation));
    }

    [Fact]
    public async Task Deny_ThenIsDeniedTrue()
    {
        var denylist = RequireDenylist();
        var tokenId = TokenId();

        await denylist.DenyAsync(Entry(tokenId, TimeSpan.FromMinutes(5)), Cancellation);

        Assert.True(await denylist.IsDeniedAsync(tokenId, Cancellation));
    }

    [Fact]
    public async Task AlreadyExpiredEntry_IsNoOp()
    {
        var denylist = RequireDenylist();
        var tokenId = TokenId();

        await denylist.DenyAsync(new TokenDenyEntry(tokenId, "subject", DateTimeOffset.UtcNow.AddSeconds(-1), "test"), Cancellation);

        Assert.False(await denylist.IsDeniedAsync(tokenId, Cancellation));
    }

    [Fact]
    public async Task Expiry_IsEnforced()
    {
        var denylist = RequireDenylist();
        var tokenId = TokenId();
        var lease = TimeSpan.FromMilliseconds(300);

        await denylist.DenyAsync(Entry(tokenId, lease), Cancellation);
        Assert.True(await denylist.IsDeniedAsync(tokenId, Cancellation));

        await Task.Delay(lease + ExpirationGrace, Cancellation);

        Assert.False(await denylist.IsDeniedAsync(tokenId, Cancellation));
    }

    [Fact]
    public async Task ReDeny_OverwritesTheEarlierEntry()
    {
        var denylist = RequireDenylist();
        var tokenId = TokenId();

        await denylist.DenyAsync(Entry(tokenId, TimeSpan.FromMilliseconds(300)), Cancellation);
        await denylist.DenyAsync(Entry(tokenId, TimeSpan.FromMinutes(5)), Cancellation);

        // The later write wins wholesale: the entry is still live past the first expiry.
        await Task.Delay(TimeSpan.FromMilliseconds(300) + ExpirationGrace, Cancellation);
        Assert.True(await denylist.IsDeniedAsync(tokenId, Cancellation));
    }

    [Fact]
    public async Task Validation_RejectsInvalidTokenIds()
    {
        var denylist = RequireDenylist();

        foreach (var bad in new[] { null!, "" })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => denylist.IsDeniedAsync(bad, Cancellation).AsTask());
            await Assert.ThrowsAnyAsync<ArgumentException>(() => denylist.DenyAsync(new TokenDenyEntry(bad, "s", DateTimeOffset.UtcNow.AddMinutes(1), "r"), Cancellation).AsTask());
        }
    }

    [Fact]
    public async Task Validation_RejectsNullEntry()
    {
        var denylist = RequireDenylist();

        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => denylist.DenyAsync(null!, Cancellation).AsTask());
    }

    [Fact]
    public async Task Validation_RejectsOversizedSubjectAndReason()
    {
        var denylist = RequireDenylist();
        var oversized = new string('x', 257);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => denylist.DenyAsync(
            new TokenDenyEntry(TokenId(), oversized, DateTimeOffset.UtcNow.AddMinutes(1), "r"), Cancellation).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => denylist.DenyAsync(
            new TokenDenyEntry(TokenId(), "s", DateTimeOffset.UtcNow.AddMinutes(1), oversized), Cancellation).AsTask());
    }

    [Fact]
    public async Task UnicodeTokenId_Roundtrips()
    {
        var denylist = RequireDenylist();
        var tokenId = $"令牌🔑{Guid.NewGuid():N}";

        await denylist.DenyAsync(Entry(tokenId, TimeSpan.FromMinutes(5)), Cancellation);

        Assert.True(await denylist.IsDeniedAsync(tokenId, Cancellation));
    }
}
