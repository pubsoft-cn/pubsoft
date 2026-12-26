namespace PubSoft.Security;


/// <summary>
/// Subject revocation epoch store - the security source of truth for "this subject's sessions
/// issued before time T must no longer validate". The epoch answers a fundamentally different
/// question than the denylist: a denylist entry is a permanent ban for one key, while an epoch
/// is a point in time - tokens issued before it die, tokens issued after it live. Session-security
/// events (password change, account disable, logout-everywhere) need the epoch shape: a bare
/// subject denylist entry also kills tokens minted after re-login, permanently locking the
/// subject out until the entry expires. Pair with refresh-family revocation
/// (<see cref="RefreshTokenFamilyService.RevokeSubjectAsync"/>) so long-lived refresh chains die
/// with the access tokens.
/// </summary>
public interface ISubjectRevocationEpochStore
{
    /// <summary>
    /// Records a revocation epoch for the subject key. Epochs are monotone: a write never moves
    /// the epoch backwards, because moving it backwards would resurrect tokens that an earlier
    /// revocation already killed. Implementations enforce the maximum.
    /// </summary>
    /// <param name="subjectKey">Opaque subject key (the same key family as denylist subject keys:
    /// configured prefix + exact subject claim value).</param>
    /// <param name="epoch">The revocation moment, UTC. Tokens whose issuance time is at or before
    /// this moment must no longer validate.</param>
    /// <param name="expiresAt">Absolute expiry of the marker. The caller must keep it at or beyond
    /// the expiry of the longest-lived token the epoch can affect - an expired marker resurrects
    /// pre-epoch tokens that are still valid.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask SetEpochAsync(string subjectKey, DateTimeOffset epoch, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);

    /// <summary>Returns the live revocation epoch for the subject key, or null when none exists.</summary>
    /// <param name="subjectKey">Opaque subject key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<DateTimeOffset?> GetEpochAsync(string subjectKey, CancellationToken cancellationToken = default);
}
