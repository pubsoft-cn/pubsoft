namespace PubSoft.Authorization;


/// <summary>
/// Permission module descriptor document (format v1) - the portable serialization of a service's
/// permission surface. Production side: services export it through the descriptor endpoint; consumption
/// side: a control plane validates, diffs and curates it into its registry. The contract types live
/// upstream so producer and consumer share one canonicalizer - reimplementing the canonical form or
/// the hash on either side makes content hashes never match.
/// </summary>
public sealed class PermissionModuleDescriptorDocument
{
    /// <summary>Contract version; v1.</summary>
    public int FormatVersion { get; set; } = 1;

    /// <summary>Identifier of the exporting service (usually the host client code).</summary>
    public string Service { get; set; } = "";

    /// <summary>Export moment, UTC.</summary>
    public DateTimeOffset GeneratedAt { get; set; }

    /// <summary>SHA-256 over the canonical serialization of <see cref="Modules"/>, formatted as
    /// <c>sha256:&lt;lowercase hex&gt;</c>. The hash binds registry provenance to a specific build of
    /// the exporting service and is the cross-channel attestation anchor: the push registration path
    /// carries the same hash, so a control plane can compare curated content against attested content.</summary>
    public string ContentHash { get; set; } = "";

    /// <summary>The exported module entries.</summary>
    public List<PermissionModuleDescriptorEntry> Modules { get; set; } = new();
}
