namespace PubSoft.ClientCapabilities;

/// <summary>Structured denial evidence: which client, which action, why the gate closed.</summary>
/// <param name="ClientCode">The caller identity the decision was made for.</param>
/// <param name="Action">The action that was evaluated.</param>
/// <param name="Reason">
/// Diagnostic reason - operational text for logs and operator diagnostics. Carrying the evidence
/// forward is deliberate: the debugging cost of a money-moving gate must be paid down at design time.
/// </param>
public sealed record ClientCapabilityDenial(string ClientCode, string Action, string Reason);
