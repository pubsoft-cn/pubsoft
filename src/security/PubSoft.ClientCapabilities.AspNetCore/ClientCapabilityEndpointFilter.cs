using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>
/// Minimal-API enforcement for the client capability matrix. Added through
/// <see cref="ClientCapabilityEndpointRouteBuilderExtensions.RequireClientCapability(RouteHandlerBuilder, string)"/>;
/// carries the action vocabulary entry as endpoint metadata for diagnostics and control-plane discovery.
/// </summary>
public sealed class ClientCapabilityEndpointFilter : IEndpointFilter
{
    private readonly string _action;

    /// <summary>Creates the filter for one action vocabulary entry.</summary>
    public ClientCapabilityEndpointFilter(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        _action = action;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var evaluator = context.HttpContext.RequestServices.GetRequiredService<IClientCapabilityEvaluator>();
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<ClientCapabilityEnforcementOptions>>().Value;
        var denial = await ClientCapabilityGate.EvaluateAsync(
            context.HttpContext, _action, evaluator, options, context.HttpContext.RequestAborted).ConfigureAwait(false);
        if (denial is not null)
        {
            // Evidence text goes to the operator through logs, not the wire: the response carries
            // enough to correlate (the action) without handing a reconnaissance map to the caller.
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "The caller is not authorized for this action.",
                detail: $"Action '{_action}' denied by the client capability matrix.");
        }

        return await next(context).ConfigureAwait(false);
    }
}
