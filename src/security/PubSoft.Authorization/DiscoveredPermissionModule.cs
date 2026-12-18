namespace PubSoft.Authorization;


/// <summary>A permission module as discovered at runtime.</summary>
public sealed record DiscoveredPermissionModule
{
    private string _clientCode = string.Empty;

    /// <summary>The module key.</summary>
    public required string ModuleKey { get; init; }
    /// <summary>Client/application code the module belongs to (empty = legacy/default client namespace).</summary>
    public string ClientCode
    {
        get => _clientCode;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 64 || !string.Equals(value, value.Trim(), System.StringComparison.Ordinal))
                throw new ArgumentException("Client codes must be trimmed and at most 64 characters.", nameof(ClientCode));
            _clientCode = value;
        }
    }
    /// <summary>Human-readable name.</summary>
    public required string DisplayName { get; init; }
    /// <summary>Optional description.</summary>
    public string? Description { get; init; }
    /// <summary>Bitmask of flags the module supports.</summary>
    public byte AvailableFlags { get; init; } = 63;
    /// <summary>Named permissions outside the bitmask space.</summary>
    public List<string> CustomPermissions { get; init; } = new();
    /// <summary>Display ordering.</summary>
    public int SortOrder { get; init; }
    /// <summary>API routes covered.</summary>
    public List<string> ApiPaths { get; init; } = new();
}
