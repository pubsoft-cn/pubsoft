namespace PubSoft.ClientCapabilities;

/// <summary>
/// One client capability grant row - the answer to "what may the caller application identified by
/// <see cref="ClientCode"/> do in this domain". Credentials (who the caller is) live in the issuer's
/// client registry; capabilities (what the caller may do) live in the target domain - authentication
/// is centralized, authorization is decentralized. The grant is a pure data shape shared by stores,
/// evaluators, and management surfaces.
/// </summary>
/// <remarks>
/// Zero-seed discipline: an empty action list admits nothing. Whitelists must be registered
/// explicitly; a missing entry is an architecture decision point, not a default.
/// </remarks>
public sealed record ClientCapabilityGrant
{
    /// <summary>Association key of the issuer's client registry entry (for example "orders-service"). Never carries credentials.</summary>
    public required string ClientCode { get; init; }

    /// <summary>Whether the grant is active. A disabled grant denies everything without deleting the registration.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>
    /// Allowed action vocabulary (dotted hierarchical names such as <c>wallet.consume</c>). An empty
    /// list denies everything. The entry <c>*</c> admits any action - the conscious platform-aggregator
    /// posture, never a default. Matching is ordinal.
    /// </summary>
    public required IReadOnlyList<string> Actions { get; init; }

    /// <summary>
    /// Optional named resource-narrowing dimensions: each dimension is an allow-list over a value the
    /// caller supplies at evaluation time (merchant ids, channel names, order-number prefixes - the
    /// domain's own vocabulary). A dimension absent from this dictionary is unconstrained; a dimension
    /// present with an empty list denies everything (fail-closed); <c>*</c> admits any value.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Dimensions { get; init; }

    /// <summary>Operator note explaining why this grant exists.</summary>
    public string? Remark { get; init; }

    /// <summary>
    /// Validates write-time shape: non-empty client code, non-empty action and dimension entries,
    /// bounded sizes. Stores call this before persisting so malformed data never enters through the
    /// first-class path; read-side leniency only covers rows edited outside it.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientCode) || ClientCode.Length > 128)
            throw new ArgumentException("Client code must be 1-128 characters.", nameof(ClientCode));
        ArgumentNullException.ThrowIfNull(Actions);
        if (Actions.Count > 256)
            throw new ArgumentException("At most 256 actions per grant.", nameof(Actions));
        foreach (var action in Actions)
        {
            if (string.IsNullOrWhiteSpace(action) || action.Length > 128)
                throw new ArgumentException("Action entries must be 1-128 characters.", nameof(Actions));
        }

        if (Dimensions is null)
            return;
        if (Dimensions.Count > 32)
            throw new ArgumentException("At most 32 dimensions per grant.", nameof(Dimensions));
        foreach (var (name, values) in Dimensions)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64)
                throw new ArgumentException("Dimension names must be 1-64 characters.", nameof(Dimensions));
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count > 512)
                throw new ArgumentException($"Dimension '{name}' holds at most 512 values.", nameof(Dimensions));
            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
                    throw new ArgumentException($"Dimension '{name}' values must be 1-256 characters.", nameof(Dimensions));
            }
        }
    }
}
