namespace PubSoft.Authorization;


/// <summary>
/// Options for the permission module descriptor contract shared by both export channels (push
/// registration and the descriptor endpoint).
/// </summary>
public sealed class PermissionModuleDescriptorOptions
{
    /// <summary>
    /// Identifier of the exporting service, used to resolve modules whose discovered client code is
    /// empty (host fanout semantic) into their canonical wire form. Required by the descriptor export
    /// endpoint. On the push registration path it enables the attestation content hash: when it is
    /// missing while modules need client-code resolution, the hash cannot be computed canonically and
    /// registration degrades to unattested with a startup warning rather than guessing an identity.
    /// </summary>
    public string? ServiceName { get; set; }
}
