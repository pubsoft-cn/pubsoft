namespace PubSoft.Authorization;


/// <summary>Endpoint posture for the permission module descriptor export endpoint.</summary>
public sealed class PermissionModuleDescriptorEndpointOptions
{
    /// <summary>
    /// Identifier of the exporting service written into the document header and used to resolve
    /// modules whose discovered client code is empty. Required - the descriptor binds registry
    /// provenance to a service identity, and a silently guessed identity corrupts the control-plane
    /// provenance chain; mapping without it throws at startup.
    /// </summary>
    public string ServiceName { get; set; } = "";

    internal PermissionModuleDescriptorEndpointOptions Validate()
    {
        if (string.IsNullOrWhiteSpace(ServiceName) || !string.Equals(ServiceName.Trim(), ServiceName, System.StringComparison.Ordinal))
            throw new InvalidOperationException(
                "PermissionModuleDescriptorEndpointOptions.ServiceName must be a non-empty trimmed service identifier - " +
                "the descriptor binds registry provenance to this identity and no fallback is guessed.");
        return this;
    }
}
