namespace PubSoft.ClientCapabilities;

/// <summary>Outcome of one capability evaluation: admit, or reject with structured evidence.</summary>
/// <param name="IsAllowed">Whether the caller is admitted.</param>
/// <param name="Denial">Structured evidence when denied; null when admitted.</param>
public sealed record ClientCapabilityDecision(bool IsAllowed, ClientCapabilityDenial? Denial = null)
{
    /// <summary>Admits the caller.</summary>
    public static ClientCapabilityDecision Allow() => new(true);

    /// <summary>Rejects the caller with structured evidence.</summary>
    public static ClientCapabilityDecision Deny(string clientCode, string action, string reason)
        => new(false, new ClientCapabilityDenial(clientCode, action, reason));
}
