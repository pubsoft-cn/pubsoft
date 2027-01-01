namespace PubSoft.Edge;

/// <summary>
/// Options for <see cref="RemoteEdgeSignKeyProvider"/>.
/// </summary>
public sealed class RemoteEdgeSignKeyOptions
{
    /// <summary>
    /// Fetches this service's registered edge sign keys from the credential registry.
    /// Return null when the registry is unavailable - the provider keeps the last good pool.
    /// Legacy bundle shape; configure exactly one of this delegate or <see cref="FetchClientPolicies"/>.
    /// </summary>
    /// <remarks>
    /// The registry call typically authenticates the caller itself (self-scoped: a service may
    /// only read keys registered under its own identity) - supply the caller credential inside
    /// the delegate; PubSoft does not bind to a specific registry SDK.
    /// </remarks>
    public Func<CancellationToken, Task<IReadOnlyList<EdgeSignKeyEntry>?>>? FetchKeys { get; set; }

    /// <summary>
    /// Fetches the authoritative registered-client policy bundle. This is the target-shape
    /// replacement for <see cref="FetchKeys"/>: entries can represent public clients without
    /// signing material and carry an explicit allowed-scheme set. Configure exactly one of
    /// <see cref="FetchKeys"/> (legacy single-pin bundles) and this delegate.
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyList<EdgeClientPolicy>?>>? FetchClientPolicies { get; set; }

    /// <summary>
    /// Local fallback sign keys (clientId -> secretKey) - dev/emergency hotfix source seeded
    /// before the first fetch and re-merged on every refresh. Registry entries win on conflict.
    /// In client-policy mode a local key is an explicitly trusted emergency client limited to Hmac;
    /// in legacy mode it preserves the historical unpinned non-MD5 behavior.
    /// </summary>
    public IDictionary<string, string>? LocalKeys { get; set; }

    /// <summary>
    /// Registry refresh interval (default 5 minutes). Key additions/rotations propagate to
    /// verifiers within one interval - a rotated key keeps verifying until the next refresh.
    /// </summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Pull synchronously on the first key lookup miss until the registry has been read once
    /// (default true). Prevents cold-start rejections while the background refresh is pending.
    /// </summary>
    public bool RefreshOnMiss { get; set; } = true;

    /// <summary>
    /// Upper bound for every registry fetch (default 10 seconds). The synchronous first-miss
    /// pull shares this budget with its wait for an in-flight refresh; on timeout the lookup
    /// fails closed. Background refreshes are bounded by the same budget - an overrunning
    /// delegate is cancelled cooperatively and abandoned (its late result is discarded) so a
    /// wedged registry client cannot block key rotation indefinitely. Delegates should honor
    /// the cancellation token; the budget is enforced even when they do not. Hosts with a
    /// legitimately slow registry should raise this value.
    /// </summary>
    public TimeSpan RefreshOnMissTimeout { get; set; } = TimeSpan.FromSeconds(10);

    internal void Validate()
    {
        if (FetchKeys is null && FetchClientPolicies is null)
            throw new ArgumentNullException(nameof(FetchKeys), "Either FetchKeys (legacy) or FetchClientPolicies must be configured.");
        if (FetchKeys is not null && FetchClientPolicies is not null)
            throw new ArgumentException("Configure either FetchKeys (legacy) or FetchClientPolicies, not both; mixing them can split key material from the authoritative client policy.", nameof(FetchClientPolicies));
        if (RefreshInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(RefreshInterval), "RefreshInterval must be positive.");
        if (RefreshOnMissTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(RefreshOnMissTimeout), "RefreshOnMissTimeout must be positive.");
    }
}
