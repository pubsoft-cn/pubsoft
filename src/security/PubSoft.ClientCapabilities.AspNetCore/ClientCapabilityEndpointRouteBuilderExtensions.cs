using Microsoft.AspNetCore.Http;

using PubSoft.ClientCapabilities.AspNetCore;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Minimal-API surface for client capability enforcement.</summary>
public static class ClientCapabilityEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Gates the endpoint behind the per-client capability matrix for the given action vocabulary
    /// entry (dotted hierarchical names such as <c>wallet.refund</c>). The action is also published
    /// as endpoint metadata so control-plane discovery can inventory the machine-facing surface.
    /// Authorization of the human track stays orthogonal - pair with <c>RequireAuthorization</c> as
    /// the host's own posture demands.
    /// </summary>
    public static RouteHandlerBuilder RequireClientCapability(this RouteHandlerBuilder builder, string action)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        builder.AddEndpointFilter(new ClientCapabilityEndpointFilter(action));
        builder.WithMetadata(new ClientCapabilityActionMetadata(action));
        return builder;
    }
}
