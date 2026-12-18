using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Options;

namespace PubSoft.Authorization;

/// <summary>Scans MVC action descriptors into discovered permission modules.</summary>
public sealed class PermissionModuleDiscovery
{
    private static readonly ModuleIdentityComparer IdentityComparer = new();
    private readonly IActionDescriptorCollectionProvider _actions;
    private readonly IEnumerable<IPermissionModuleProvider> _providers;
    private readonly PermissionModuleDiscoveryOptions _options;

    /// <summary>Creates the scanner over action descriptors and providers.</summary>
    public PermissionModuleDiscovery(
        IActionDescriptorCollectionProvider actions,
        IEnumerable<IPermissionModuleProvider> providers,
        IOptions<PermissionModuleDiscoveryOptions>? options = null)
    {
        _actions = actions;
        _providers = providers;
        _options = options?.Value ?? new PermissionModuleDiscoveryOptions();
    }

    /// <summary>Scans and returns the discovered module set.</summary>
    public IReadOnlyList<DiscoveredPermissionModule> Scan()
    {
        var modules = new Dictionary<(string ModuleKey, string ClientCode), ModuleAcc>(IdentityComparer);
        var providerOrder = ProviderOrderMap();

        foreach (var descriptor in _actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            if (descriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()) continue;
            foreach (var target in ResolveTargets(descriptor))
            {
                if (!modules.TryGetValue(target, out var acc))
                {
                    acc = new ModuleAcc();
                    modules[target] = acc;
                }
                acc.Merge(descriptor, _options, target);
            }
        }

        foreach (var key in providerOrder.Keys)
            modules.TryAdd((key, string.Empty), new ModuleAcc());

        return modules.Select(kv =>
        {
            var (key, acc) = (kv.Key, kv.Value);
            var provider = _providers.FirstOrDefault(p => p.All.Contains(key.ModuleKey, StringComparer.OrdinalIgnoreCase));
            var declaredAvailableFlags = acc.PinAvailableFlags ?? provider?.GetAvailableFlags(key.ModuleKey) ?? 63;
            return new DiscoveredPermissionModule
            {
                ModuleKey = key.ModuleKey,
                ClientCode = key.ClientCode,
                DisplayName = acc.PinDisplayName ?? provider?.GetDisplayName(key.ModuleKey) ?? key.ModuleKey,
                Description = acc.PinDescription ?? provider?.GetDescription(key.ModuleKey),
                AvailableFlags = (byte)(declaredAvailableFlags | acc.RequiredFlagBits),
                CustomPermissions = acc.CustomPermissions.Distinct(StringComparer.Ordinal).OrderBy(x => x).ToList(),
                SortOrder = acc.PinSortOrder > 0 ? acc.PinSortOrder.Value
                    : provider?.GetSortOrder(key.ModuleKey) ?? (providerOrder.TryGetValue(key.ModuleKey, out var i) ? i * 10 : 9999),
                ApiPaths = acc.ApiPaths.Distinct(StringComparer.Ordinal).OrderBy(x => x).ToList(),
            };
        }).OrderBy(m => m.SortOrder).ThenBy(m => m.ModuleKey).ThenBy(m => m.ClientCode, StringComparer.Ordinal).ToList();
    }

    private IReadOnlyList<(string ModuleKey, string ClientCode)> ResolveTargets(ControllerActionDescriptor action)
    {
        var pin = ResolvePin(action);
        string? ResolveClientCode() => _options.ClientCodeResolver?.Invoke(action);
        var customModuleKey = _options.ModuleKeyResolver?.Invoke(action);
        if (customModuleKey is not null)
        {
            var pinClientCode = pin is not null
                && string.Equals(pin.ModuleKey, customModuleKey, StringComparison.OrdinalIgnoreCase)
                    ? pin.ClientCode
                    : null;
            return [(customModuleKey, ResolveClientCode() ?? pinClientCode ?? string.Empty)];
        }

        var targets = new List<(string ModuleKey, string ClientCode)>();
        var seen = new HashSet<(string ModuleKey, string ClientCode)>(IdentityComparer);
        void AddTarget(string moduleKey, string clientCode)
        {
            var target = (moduleKey, clientCode);
            if (seen.Add(target))
                targets.Add(target);
        }

        foreach (var requirement in action.EndpointMetadata.OfType<RequirePermissionAttribute>())
            AddTarget(requirement.ModuleKey, requirement.ClientCode);
        foreach (var requirement in action.EndpointMetadata.OfType<RequireCustomPermissionAttribute>())
            AddTarget(requirement.ModuleKey, requirement.ClientCode);
        foreach (var requirement in action.EndpointMetadata.OfType<RequireExtPermissionAttribute>())
            AddTarget(requirement.ModuleKey, requirement.ClientCode);
        if (targets.Count > 0)
            return targets;

        if (pin is not null)
            return [(pin.ModuleKey, ResolveClientCode() ?? pin.ClientCode)];

        var routeModuleKey = ResolveRouteModule(action);
        return routeModuleKey is null ? [] : [(routeModuleKey, ResolveClientCode() ?? string.Empty)];
    }

    private static PermissionModuleAttribute? ResolvePin(ControllerActionDescriptor action)
    {
        // MVC orders controller metadata before action metadata. Taking the last pin preserves
        // action-level override semantics while still consuming the exact endpoint metadata the
        // enforcement filter sees (no parallel reflection interpretation).
        return action.EndpointMetadata.OfType<PermissionModuleAttribute>().LastOrDefault();
    }

    private string? ResolveRouteModule(ControllerActionDescriptor action)
    {
        var route = action.AttributeRouteInfo?.Template ?? action.RouteValues["controller"] ?? "";
        return _options.RouteModuleMap
            .Where(entry => IsRoutePrefixMatch(route, entry.Key))
            .OrderByDescending(entry => entry.Key.TrimEnd('/').Length)
            .Select(entry => entry.Value)
            .FirstOrDefault();
    }

    private static bool IsRoutePrefixMatch(string routeTemplate, string configuredPrefix)
    {
        var prefix = configuredPrefix.TrimEnd('/');
        if (prefix.Length == 0)
            return false;
        return routeTemplate.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || routeTemplate.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private Dictionary<string, int> ProviderOrderMap()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var i = 1;
        foreach (var key in _providers.SelectMany(p => p.All).Distinct())
            map.TryAdd(key, i++);
        return map;
    }

    private static bool IsTarget(
        string moduleKey,
        string clientCode,
        (string ModuleKey, string ClientCode) target)
        => string.Equals(moduleKey, target.ModuleKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(clientCode, target.ClientCode, StringComparison.Ordinal);

    private sealed class ModuleIdentityComparer : IEqualityComparer<(string ModuleKey, string ClientCode)>
    {
        public bool Equals((string ModuleKey, string ClientCode) x, (string ModuleKey, string ClientCode) y)
            => string.Equals(x.ModuleKey, y.ModuleKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ClientCode, y.ClientCode, StringComparison.Ordinal);

        public int GetHashCode((string ModuleKey, string ClientCode) obj)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ModuleKey), StringComparer.Ordinal.GetHashCode(obj.ClientCode));
    }

    private sealed class ModuleAcc
    {
        public readonly List<string> CustomPermissions = new();
        public readonly List<string> ApiPaths = new();
        public string? PinDisplayName;
        public string? PinDescription;
        public int? PinSortOrder;
        public byte? PinAvailableFlags;
        public byte RequiredFlagBits;

        public void Merge(
            ControllerActionDescriptor action,
            PermissionModuleDiscoveryOptions options,
            (string ModuleKey, string ClientCode) target)
        {
            var pin = ResolvePin(action);
            var pinApplies = pin is not null
                && string.Equals(pin.ModuleKey, target.ModuleKey, StringComparison.OrdinalIgnoreCase)
                && (pin.ClientCode.Length == 0 || string.Equals(pin.ClientCode, target.ClientCode, StringComparison.Ordinal));

            PinDisplayName ??= options.PinDisplayNameResolver?.Invoke(action) ?? (pinApplies ? pin?.DisplayName : null);
            PinDescription ??= options.PinDescriptionResolver?.Invoke(action) ?? (pinApplies ? pin?.Description : null);
            PinSortOrder ??= options.PinSortOrderResolver?.Invoke(action);
            if (PinSortOrder is null && pinApplies && pin!.SortOrder != 0)
                PinSortOrder = pin.SortOrder;
            PinAvailableFlags ??= options.PinAvailableFlagsResolver?.Invoke(action);

            foreach (var requirement in action.EndpointMetadata.OfType<RequirePermissionAttribute>())
                if (IsTarget(requirement.ModuleKey, requirement.ClientCode, target))
                    RequiredFlagBits = (byte)(RequiredFlagBits | (byte)requirement.Flags);

            if (options.CustomPermissionsExtractor is { } extractor)
                CustomPermissions.AddRange(extractor(action));
            foreach (var requirement in action.EndpointMetadata.OfType<RequireCustomPermissionAttribute>())
                if (IsTarget(requirement.ModuleKey, requirement.ClientCode, target))
                {
                    RequiredFlagBits = (byte)(RequiredFlagBits | (byte)PermissionFlags.Custom);
                    CustomPermissions.Add(requirement.PermissionName);
                }
            foreach (var requirement in action.EndpointMetadata.OfType<RequireExtPermissionAttribute>())
                if (IsTarget(requirement.ModuleKey, requirement.ClientCode, target))
                    RequiredFlagBits = (byte)(RequiredFlagBits | (byte)PermissionFlags.Custom);

            var methods = action.EndpointMetadata.OfType<HttpMethodActionConstraint>()
                .SelectMany(m => m.HttpMethods).DefaultIfEmpty("GET");
            var route = action.AttributeRouteInfo?.Template ?? action.RouteValues["controller"] ?? "";
            foreach (var m in methods)
                ApiPaths.Add($"{m} /{route.TrimStart('/')}");
        }
    }
}
