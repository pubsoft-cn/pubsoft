namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>Which callers the capability gate applies to.</summary>
public enum ClientCapabilityEnforcementPosture
{
    /// <summary>
    /// Every caller must carry a client identity claim and pass the matrix - the correct default
    /// for endpoints that exist to serve machine callers, and the strictest posture.
    /// </summary>
    All = 0,

    /// <summary>
    /// Only callers presenting the configured machine marker (caller-type claim value) are gated;
    /// other authenticated principals pass untouched because user-level authorization is an
    /// orthogonal track the matrix deliberately does not model. Unauthenticated requests are
    /// still denied - a gate that cannot establish which track a caller rides cannot pass it.
    /// </summary>
    MachineOnly = 1,
}

/// <summary>Caller identity resolution and posture for the capability enforcement surfaces.</summary>
public sealed class ClientCapabilityEnforcementOptions
{
    /// <summary>
    /// Claim type carrying the caller's client identity, default <c>cid</c> - the same vocabulary
    /// the dual-JWT client-key resolution uses, so one claim serves both surfaces. Hosts whose
    /// issuer emits a different claim configure it here.
    /// </summary>
    public string ClientCodeClaimType { get; set; } = "cid";

    /// <summary>Which callers the gate applies to; default <see cref="ClientCapabilityEnforcementPosture.All"/>.</summary>
    public ClientCapabilityEnforcementPosture Posture { get; set; } = ClientCapabilityEnforcementPosture.All;

    /// <summary>
    /// Claim type marking the caller's track for <see cref="ClientCapabilityEnforcementPosture.MachineOnly"/>.
    /// Required in that posture; meaningless otherwise.
    /// </summary>
    public string? CallerTypeClaimType { get; set; }

    /// <summary>
    /// The caller-type claim value identifying machine callers for
    /// <see cref="ClientCapabilityEnforcementPosture.MachineOnly"/> (ordinal comparison). Required in
    /// that posture; meaningless otherwise.
    /// </summary>
    public string? MachineCallerTypeValue { get; set; }

    /// <summary>Registration-time shape validation; returns the failure message or null.</summary>
    internal string? Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientCodeClaimType))
            return "ClientCodeClaimType must not be empty - the gate needs to know which claim carries the caller identity.";
        if (Posture == ClientCapabilityEnforcementPosture.MachineOnly)
        {
            if (string.IsNullOrWhiteSpace(CallerTypeClaimType))
                return "MachineOnly posture requires CallerTypeClaimType - otherwise the gate cannot tell machine callers apart.";
            if (string.IsNullOrWhiteSpace(MachineCallerTypeValue))
                return "MachineOnly posture requires MachineCallerTypeValue - otherwise the gate cannot tell machine callers apart.";
        }

        return null;
    }
}
