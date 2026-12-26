namespace PubSoft.Auditing.AspNetCore;

/// <summary>
/// Options for the mapped audit query endpoints. Two deliberate posture decisions live here,
/// both defaulting to the safe side: sensitive payload capture stays off the wire, and the
/// cross-tenant read is a static per-endpoint privilege surface rather than a query parameter -
/// clients can never toggle it from the outside.
/// </summary>
public sealed class AuditQueryEndpointOptions
{
    /// <summary>
    /// Exposes the free-form payload captures on the wire: <c>detail</c>, <c>requestBody</c>,
    /// <c>responseBody</c>, and entity-change <c>propertiesJson</c>. These fields can carry
    /// business data or capture artifacts, so the default wire suppresses them entirely -
    /// the JSON properties are absent, not null. Opt in only when the mapped endpoint's
    /// authorization policy is scoped to operators who may read captured payloads.
    /// </summary>
    public bool ExposeSensitivePayloads { get; set; }

    /// <summary>
    /// Answers queries across all tenants when no ambient tenant context is present (the
    /// platform-admin surface). When false, a tenantless context yields empty results - the
    /// fail-closed reading. This is a static per-endpoint decision: hosts needing both
    /// tenant-scoped and platform-scoped surfaces map two endpoints with different paths and
    /// authorization policies. The ambient tenant scoping itself is unaffected - rows of other
    /// tenants are never visible inside a tenant context.
    /// </summary>
    public bool IncludeAllTenants { get; set; }

    /// <summary>
    /// Maximum accepted <c>keyword</c> length; longer keywords are rejected with 400 rather
    /// than silently truncated. Bounded 16-1024.
    /// </summary>
    public int MaxKeywordLength { get; set; } = 200;

    /// <summary>Validates the options, throwing on out-of-range values.</summary>
    public AuditQueryEndpointOptions Validate()
    {
        if (MaxKeywordLength < 16 || MaxKeywordLength > 1024)
            throw new ArgumentOutOfRangeException(nameof(MaxKeywordLength));
        return this;
    }
}
