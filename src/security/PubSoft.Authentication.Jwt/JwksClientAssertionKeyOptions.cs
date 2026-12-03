namespace PubSoft.Authentication.Jwt;

/// <summary>Options for <see cref="JwksClientAssertionKeyProvider"/>.</summary>
public sealed class JwksClientAssertionKeyOptions
{
    /// <summary>
    /// Fetches one client's JWKS document (RFC 7517 JSON text) from the credential registry,
    /// keyed by client id. Return null when the registry is unavailable or the client is unknown.
    /// Required. The registry call typically authenticates the caller itself - supply that
    /// credential inside the delegate; PubSoft does not bind to a registry SDK.
    /// </summary>
    public Func<string, CancellationToken, Task<string?>>? FetchJwks { get; set; }

    /// <summary>
    /// How long a fetched key set is served before re-fetching (default 5 minutes). Rotated-out
    /// keys stop verifying within this window - the provider never serves expired sets.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a failed or empty fetch is negatively cached (default 1 minute) - bounds the
    /// registry call rate when unknown clients are probed.
    /// </summary>
    public TimeSpan MissCacheDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Maximum distinct client ids held in the cache (default 1024). Beyond the cap the
    /// soonest-expiring entry is evicted - bounds retained state when callers probe many
    /// unique client ids.
    /// </summary>
    public int MaxCacheEntries { get; set; } = 1024;

    /// <summary>
    /// Maximum number of JWKs accepted from a single fetched JWKS document (default 64).
    /// A document claiming more keys is rejected before RSA key validation and import.
    /// </summary>
    public int MaxKeysPerDocument { get; set; } = 64;

    /// <summary>
    /// Maximum UTF-8 byte length accepted for one fetched JWKS document (default 256 KiB).
    /// Oversized input is rejected before JSON parsing.
    /// </summary>
    public int MaxDocumentBytes { get; set; } = 256 * 1024;

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(FetchJwks);
        if (CacheDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(CacheDuration), "CacheDuration must be positive.");
        if (MissCacheDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MissCacheDuration), "MissCacheDuration must be positive.");
        if (MaxCacheEntries <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxCacheEntries), "MaxCacheEntries must be positive.");
        if (MaxKeysPerDocument <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxKeysPerDocument), "MaxKeysPerDocument must be positive.");
        if (MaxDocumentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxDocumentBytes), "MaxDocumentBytes must be positive.");
    }
}
