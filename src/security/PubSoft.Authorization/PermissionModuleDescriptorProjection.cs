namespace PubSoft.Authorization;


/// <summary>
/// Projection from discovered modules to wire entries - the single resolution point both export
/// channels share. Entries whose discovered client code is empty (the host fanout semantic) resolve
/// to the exporting service name, so the push registration hash and the export document hash are
/// computed over identically resolved content and remain comparable across channels.
/// </summary>
public static class PermissionModuleDescriptorProjection
{
    /// <summary>
    /// Projects discovered modules to wire entries, resolving empty client codes to
    /// <paramref name="serviceName"/>. Collection fields are normalized to empty lists so the wire
    /// shape never distinguishes null from empty (they are canonically equivalent for the hash).
    /// </summary>
    /// <exception cref="ArgumentException">A module requires client-code resolution but no service
    /// name was supplied.</exception>
    public static IReadOnlyList<PermissionModuleDescriptorEntry> Project(
        IEnumerable<DiscoveredPermissionModule> modules, string? serviceName)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var entries = new List<PermissionModuleDescriptorEntry>();
        foreach (var module in modules)
        {
            var clientCode = module.ClientCode;
            if (string.IsNullOrWhiteSpace(clientCode))
            {
                if (string.IsNullOrWhiteSpace(serviceName))
                    throw new ArgumentException(
                        $"Module '{module.ModuleKey}' has no client code and requires resolution to the exporting " +
                        "service name - configure PermissionModuleDescriptorOptions.ServiceName.",
                        nameof(serviceName));
                clientCode = serviceName;
            }

            entries.Add(new PermissionModuleDescriptorEntry
            {
                ModuleKey = module.ModuleKey,
                ClientCode = clientCode,
                DisplayName = module.DisplayName ?? "",
                Description = module.Description,
                AvailableFlags = module.AvailableFlags,
                CustomPermissions = module.CustomPermissions?.ToList() ?? new List<string>(),
                SortOrder = module.SortOrder,
                ApiPaths = module.ApiPaths?.ToList() ?? new List<string>(),
            });
        }

        return entries;
    }

    /// <summary>
    /// Whether the module set can be projected without a service name - false exactly when at least
    /// one module carries an empty client code that would require resolution.
    /// </summary>
    public static bool RequiresServiceName(IEnumerable<DiscoveredPermissionModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return modules.Any(module => string.IsNullOrWhiteSpace(module.ClientCode));
    }
}
