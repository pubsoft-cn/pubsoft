namespace PubSoft.Security.Redis;

/// <summary>Bounded options for the Redis subject revocation epoch store.</summary>
public sealed class RedisSubjectRevocationEpochStoreOptions
{
    /// <summary>Key prefix for all epoch entries; non-empty and &lt;=64 chars.</summary>
    public string KeyPrefix { get; set; } = "pubsoft:revepoch:";

    /// <summary>Redis logical database index; -1 uses the connection default.</summary>
    public int Database { get; set; } = -1;

    /// <summary>Maximum accepted subject key length; 1-256.</summary>
    public int MaxSubjectKeyLength { get; set; } = 256;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(KeyPrefix) || KeyPrefix.Length > 64)
            throw new ArgumentOutOfRangeException(nameof(KeyPrefix), KeyPrefix, "KeyPrefix must be non-empty and <=64 characters.");
        if (Database < -1)
            throw new ArgumentOutOfRangeException(nameof(Database), Database, "Database must be -1 or a valid Redis database index.");
        if (MaxSubjectKeyLength is < 1 or > 256)
            throw new ArgumentOutOfRangeException(nameof(MaxSubjectKeyLength), MaxSubjectKeyLength, "MaxSubjectKeyLength must be between 1 and 256.");
    }
}
