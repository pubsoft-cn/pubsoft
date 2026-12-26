using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>
/// The shared gate every enforcement surface funnels through: resolve the caller identity from the
/// configured claim, apply the posture, evaluate. Resolution outcomes:
/// unauthenticated requests deny in every posture (the gate cannot establish which track the caller
/// rides); in <see cref="ClientCapabilityEnforcementPosture.MachineOnly"/> a principal that does not
/// present the machine marker bypasses evaluation entirely - user-level authorization is an
/// orthogonal track the matrix deliberately does not model.
/// </summary>
public static class ClientCapabilityGate
{
    /// <summary>
    /// Evaluates the gate for one request. Returns null to pass the request through (admitted, or
    /// bypassed under MachineOnly); otherwise the denial evidence to surface as a 403.
    /// </summary>
    public static async Task<ClientCapabilityDenial?> EvaluateAsync(
        HttpContext httpContext,
        string action,
        IClientCapabilityEvaluator evaluator,
        ClientCapabilityEnforcementOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(options);

        var principal = httpContext.User;
        if (principal?.Identity is not ClaimsIdentity { IsAuthenticated: true })
        {
            return new ClientCapabilityDenial("", action,
                "unauthenticated request - the capability gate cannot establish which track the caller rides");
        }

        if (options.Posture == ClientCapabilityEnforcementPosture.MachineOnly)
        {
            var callerType = principal.FindFirst(options.CallerTypeClaimType!)?.Value;
            if (!string.Equals(callerType, options.MachineCallerTypeValue, StringComparison.Ordinal))
                return null; // user track - orthogonal to the machine matrix by design
        }

        var clientCode = principal.FindFirst(options.ClientCodeClaimType)?.Value;
        if (string.IsNullOrWhiteSpace(clientCode))
        {
            return new ClientCapabilityDenial("", action,
                $"caller carries no '{options.ClientCodeClaimType}' claim - cannot prove a client identity");
        }

        var decision = await evaluator.CheckAsync(clientCode, action, dimensionValues: null, cancellationToken).ConfigureAwait(false);
        return decision.IsAllowed ? null : decision.Denial;
    }
}
