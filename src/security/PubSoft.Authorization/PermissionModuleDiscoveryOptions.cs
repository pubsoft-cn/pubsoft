using Microsoft.AspNetCore.Mvc.Controllers;

namespace PubSoft.Authorization;


/// <summary>How permission modules are discovered from MVC descriptors.</summary>
public sealed class PermissionModuleDiscoveryOptions
{
    /// <summary>Custom module-key resolver; defaults to convention/attribute.</summary>
    public Func<ControllerActionDescriptor, string?>? ModuleKeyResolver { get; set; }
    /// <summary>
    /// Custom client-code resolver for custom module-key, pin, and route resolution. Requirement
    /// attributes carry their own client code and therefore take precedence over this hook.
    /// </summary>
    public Func<ControllerActionDescriptor, string?>? ClientCodeResolver { get; set; }
    /// <summary>Display-name resolver.</summary>
    public Func<ControllerActionDescriptor, string?>? PinDisplayNameResolver { get; set; }
    /// <summary>Description resolver.</summary>
    public Func<ControllerActionDescriptor, string?>? PinDescriptionResolver { get; set; }
    /// <summary>Sort-order resolver.</summary>
    public Func<ControllerActionDescriptor, int?>? PinSortOrderResolver { get; set; }
    /// <summary>Available-flags resolver.</summary>
    public Func<ControllerActionDescriptor, byte?>? PinAvailableFlagsResolver { get; set; }
    /// <summary>Extracts named permissions an action requires.</summary>
    public Func<ControllerActionDescriptor, IEnumerable<string>>? CustomPermissionsExtractor { get; set; }
    /// <summary>Route-prefix -> module-key map for endpoints without explicit keys.</summary>
    public Dictionary<string, string> RouteModuleMap { get; } = new(StringComparer.OrdinalIgnoreCase);
}
