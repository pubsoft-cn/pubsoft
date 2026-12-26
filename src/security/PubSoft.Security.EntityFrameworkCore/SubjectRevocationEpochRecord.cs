namespace PubSoft.Security.EntityFrameworkCore;

/// <summary>EF persistence record for one subject's revocation epoch.</summary>
public sealed class SubjectRevocationEpochRecord
{
    /// <summary>Snowflake primary key; application-assigned via IIdGenerator, never store-generated.</summary>
    public long Id { get; set; }

    /// <summary>Derived subject key (prefix + exact claim value); unique.</summary>
    public string SubjectKey { get; set; } = string.Empty;

    /// <summary>UTC revocation epoch: tokens issued at or before this instant are rejected.</summary>
    public DateTimeOffset Epoch { get; set; }

    /// <summary>UTC expiry of the marker; it stops matching past this instant.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
