namespace PubSoft.Security.Redis;

/// <summary>Bounded options for the Redis refresh-token family store.</summary>
public sealed class RedisRefreshTokenFamilyStoreOptions
{
    /// <summary>Key prefix for all family entries; non-empty and &lt;=64 chars.</summary>
    public string KeyPrefix { get; set; } = "pubsoft:rtf:";

    /// <summary>Redis logical database index; -1 uses the connection default.</summary>
    public int Database { get; set; } = -1;

    /// <summary>Maximum accepted subject length; 1-1024.</summary>
    public int MaxSubjectLength { get; set; } = 256;

    /// <summary>Total save attempts including the first one; 1-5. Every write step is idempotent, so retrying the whole save is safe.</summary>
    public int SaveMaxAttempts { get; set; } = 3;

    /// <summary>Initial delay before a transient save retry; positive and at most 10 seconds.</summary>
    public TimeSpan SaveRetryInitialDelay { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Maximum exponential save retry delay; at least the initial delay and at most 30 seconds.</summary>
    public TimeSpan SaveRetryMaxDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Whether subject revocation reconciles the accelerative subject index against token records.
    /// Enabled by default because the index is non-authoritative; disabling it reverts to index-only
    /// revocation and must be a deliberate deployment decision.
    /// </summary>
    public bool RevocationScanFallbackEnabled { get; set; } = true;

    /// <summary>SCAN page size used by subject-index reconciliation; 1-5000.</summary>
    public int RevocationScanPageSize { get; set; } = 500;

    /// <summary>
    /// Maximum token keys inspected by one subject-index reconciliation scan; 1-1,000,000.
    /// Exceeding the budget fails the revocation loudly instead of silently revoking an incomplete set.
    /// </summary>
    public int MaxRevocationScanKeys { get; set; } = 100_000;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(KeyPrefix) || KeyPrefix.Length > 64)
            throw new ArgumentOutOfRangeException(nameof(KeyPrefix), KeyPrefix, "KeyPrefix must be non-empty and <=64 characters.");
        if (Database < -1)
            throw new ArgumentOutOfRangeException(nameof(Database), Database, "Database must be -1 or a valid Redis database index.");
        if (MaxSubjectLength is < 1 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(MaxSubjectLength), MaxSubjectLength, "MaxSubjectLength must be between 1 and 1024.");
        if (SaveMaxAttempts is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(SaveMaxAttempts), SaveMaxAttempts, "SaveMaxAttempts must be between 1 and 5.");
        if (SaveRetryInitialDelay <= TimeSpan.Zero || SaveRetryInitialDelay > TimeSpan.FromSeconds(10))
            throw new ArgumentOutOfRangeException(nameof(SaveRetryInitialDelay), SaveRetryInitialDelay, "SaveRetryInitialDelay must be positive and at most 10 seconds.");
        if (SaveRetryMaxDelay < SaveRetryInitialDelay || SaveRetryMaxDelay > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(SaveRetryMaxDelay), SaveRetryMaxDelay, "SaveRetryMaxDelay must be at least SaveRetryInitialDelay and at most 30 seconds.");
        if (RevocationScanPageSize is < 1 or > 5000)
            throw new ArgumentOutOfRangeException(nameof(RevocationScanPageSize), RevocationScanPageSize, "RevocationScanPageSize must be between 1 and 5000.");
        if (MaxRevocationScanKeys is < 1 or > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(MaxRevocationScanKeys), MaxRevocationScanKeys, "MaxRevocationScanKeys must be between 1 and 1,000,000.");
    }
}
