namespace PubSoft.Authorization;


/// <summary>One client-scoped batch of discovered modules passed to a registration sink.</summary>
public sealed record PermissionModuleRegistrationContext
{
    private IReadOnlyList<DiscoveredPermissionModule> _modules = [];
    private string _clientCode = string.Empty;

    /// <summary>The modules in this batch.</summary>
    public required IReadOnlyList<DiscoveredPermissionModule> Modules
    {
        get => _modules;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Any(module => module is null))
                throw new ArgumentException("Discovered module batches cannot contain null entries.", nameof(Modules));
            _modules = value;
        }
    }

    /// <summary>Client/application code for this batch (empty = legacy/default client namespace).</summary>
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
}
