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

    /// <summary>
    /// Canonical content hash of the whole scan this batch belongs to, formatted as
    /// <c>sha256:&lt;lowercase hex&gt;</c>; identical across every batch of one scan. The hash is the
    /// attestation anchor of the push channel: it is computed over the same canonical projection as
    /// the export document, so a control plane can compare push-attested content against curated
    /// imports - a mismatch is drift. Null when the hash could not be computed canonically (modules
    /// requiring client-code resolution while no service name is configured) or when the registrar
    /// was constructed through a legacy constructor; a null hash is an unattested registration, never
    /// a guess.
    /// </summary>
    public string? ContentHash { get; init; }
}
