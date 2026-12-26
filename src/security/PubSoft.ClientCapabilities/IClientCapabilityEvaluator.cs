namespace PubSoft.ClientCapabilities;

/// <summary>
/// The enforcement-facing evaluation API: given a caller identity, an action, and optional
/// dimension values, decide admit or deny-with-evidence. Implementations cache grant snapshots
/// (including negative results) so enforcement never hits the store per request; evaluation
/// semantics are exactly <see cref="ClientCapabilityEvaluation"/>.
/// </summary>
public interface IClientCapabilityEvaluator
{
    /// <summary>Evaluates one attempted action. Never throws for grant-side data conditions - malformed or missing data fails closed as a denial.</summary>
    Task<ClientCapabilityDecision> CheckAsync(
        string clientCode,
        string action,
        IReadOnlyDictionary<string, string?>? dimensionValues = null,
        CancellationToken cancellationToken = default);
}
