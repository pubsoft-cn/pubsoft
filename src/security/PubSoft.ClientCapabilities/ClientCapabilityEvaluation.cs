namespace PubSoft.ClientCapabilities;

/// <summary>
/// Pure evaluation of a grant against one action plus optional dimension values - the single
/// decision point every enforcement surface shares. Fail-closed semantics, in evaluation order:
/// no registered grant denies; a disabled grant denies; an empty action list denies everything;
/// an unlisted action denies; a configured dimension with an empty list denies; a configured
/// dimension the request supplies no value for denies (the caller cannot prove it is in scope);
/// an unlisted dimension value denies. The entry <c>*</c> in any list admits any value for that
/// gate. Matching is ordinal - the action vocabulary is a contract, not a suggestion.
/// </summary>
public static class ClientCapabilityEvaluation
{
    /// <summary>Evaluates <paramref name="action"/> and <paramref name="dimensionValues"/> against the grant.</summary>
    /// <param name="grant">The registered grant, or null when the client has none.</param>
    /// <param name="clientCode">Caller identity - carried into denial evidence.</param>
    /// <param name="action">The action being attempted.</param>
    /// <param name="dimensionValues">
    /// Request-side values for configured dimensions, keyed by dimension name. Missing keys are
    /// missing values: a configured dimension the request cannot supply a value for denies.
    /// </param>
    public static ClientCapabilityDecision Evaluate(
        ClientCapabilityGrant? grant,
        string clientCode,
        string action,
        IReadOnlyDictionary<string, string?>? dimensionValues = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        if (grant is null)
            return ClientCapabilityDecision.Deny(clientCode, action,
                $"client '{clientCode}' has no capability grant registered - whitelist entries must be explicit");
        if (!string.Equals(grant.ClientCode, clientCode, StringComparison.Ordinal))
            // a store serving rows keyed to another client is broken; never let a mismatched row
            // leak its capabilities across clients
            return ClientCapabilityDecision.Deny(clientCode, action,
                $"capability store returned a grant keyed to '{grant.ClientCode}' while evaluating '{clientCode}' - store defect");
        if (!grant.IsEnabled)
            return ClientCapabilityDecision.Deny(clientCode, action,
                $"client '{clientCode}' capability grant is disabled");
        if (grant.Actions.Count == 0)
            return ClientCapabilityDecision.Deny(clientCode, action,
                $"client '{clientCode}' has no actions registered - whitelists must be explicit");
        if (!Matches(grant.Actions, action))
            return ClientCapabilityDecision.Deny(clientCode, action,
                $"action '{action}' is not in client '{clientCode}'s allowed actions");

        if (grant.Dimensions is { Count: > 0 } dimensions)
        {
            // Sorted iteration keeps denial evidence deterministic across evaluation runs.
            foreach (var (name, values) in dimensions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (values.Count == 0)
                    return ClientCapabilityDecision.Deny(clientCode, action,
                        $"dimension '{name}' is configured with an empty list for client '{clientCode}'");
                if (dimensionValues is null || !dimensionValues.TryGetValue(name, out var value) || value is null)
                    return ClientCapabilityDecision.Deny(clientCode, action,
                        $"dimension '{name}' requires a value the request does not supply");
                if (!Matches(values, value))
                    return ClientCapabilityDecision.Deny(clientCode, action,
                        $"dimension '{name}' does not allow value '{value}' for client '{clientCode}'");
            }
        }

        return ClientCapabilityDecision.Allow();
    }

    /// <summary>Ordinal membership with the explicit <c>*</c> wildcard entry.</summary>
    public static bool Matches(IReadOnlyList<string> entries, string value)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(value);
        foreach (var entry in entries)
        {
            if (string.Equals(entry, "*", StringComparison.Ordinal) || string.Equals(entry, value, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
