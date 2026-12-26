namespace PubSoft.Authorization;


/// <summary>
/// One module entry of the permission module descriptor wire contract (format v1). The entry is
/// the portable serialization shape of <see cref="DiscoveredPermissionModule"/>; the two shapes are
/// deliberately separate types so the wire contract can version independently of the in-memory
/// discovery model. All fields participate in the canonical content hash.
/// </summary>
public sealed class PermissionModuleDescriptorEntry
{
    /// <summary>Module key as declared by the requiring attributes or providers.</summary>
    public string ModuleKey { get; set; } = "";

    /// <summary>Client/application namespace of the module; never empty on the wire - entries whose
    /// discovered client code was empty are resolved to the exporting service name at projection time.</summary>
    public string ClientCode { get; set; } = "";

    /// <summary>Human-facing module name.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Optional human-facing description.</summary>
    public string? Description { get; set; }

    /// <summary>Bitmask of permission flags the module can grant (maximum 63 for six flags).</summary>
    public byte AvailableFlags { get; set; } = 63;

    /// <summary>Custom (non-bitwise) permission names declared by the module; empty when none.</summary>
    public List<string>? CustomPermissions { get; set; }

    /// <summary>Presentation ordering hint; lower values sort first.</summary>
    public int SortOrder { get; set; }

    /// <summary>API paths gated by the module - a discovery byproduct useful for control-plane display.</summary>
    public List<string>? ApiPaths { get; set; }

    /// <summary>Reserved classification slot (business/machine/internal) - v1 exporters do not produce
    /// it and the schema tolerates its absence.</summary>
    public string? Kind { get; set; }
}
