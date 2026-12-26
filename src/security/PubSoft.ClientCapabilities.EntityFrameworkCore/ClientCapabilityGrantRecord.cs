namespace PubSoft.ClientCapabilities.EntityFrameworkCore;

/// <summary>
/// EF row shape for one client capability grant. Lists persist as JSON string arrays - the storage
/// shape credential registries already use. The host owns the schema and migrations; map via
/// <see cref="ClientCapabilityStateModelBuilderExtensions.ConfigurePubSoftClientCapabilityState"/>.
/// </summary>
public sealed class ClientCapabilityGrantRecord
{
    /// <summary>Snowflake id, host-generated.</summary>
    public long Id { get; set; }

    /// <summary>Association key of the issuer's client registry entry. Unique.</summary>
    public string ClientCode { get; set; } = "";

    /// <summary>Whether the grant is active.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Allowed actions as a JSON string array; empty or malformed denies everything at evaluation.</summary>
    public string ActionsJson { get; set; } = "[]";

    /// <summary>Optional dimension narrowing as a JSON object of name to string-array; null when unconstrained.</summary>
    public string? DimensionsJson { get; set; }

    /// <summary>Operator note explaining why this grant exists.</summary>
    public string? Remark { get; set; }

    /// <summary>Creation moment, UTC ticks.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Last mutation moment, UTC ticks.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
