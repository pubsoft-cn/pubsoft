using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>
/// MVC enforcement for the client capability matrix: gates the action behind the per-client
/// capability grant. The action vocabulary is static per endpoint - dotted hierarchical names such
/// as <c>wallet.refund</c>. Endpoints needing resource-narrowing dimensions evaluate
/// <see cref="IClientCapabilityEvaluator"/> directly in the service layer, because dimension values
/// live in request DTOs and domain ownership relationships no attribute can extract generically.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequireClientCapabilityAttribute : Attribute, IAsyncActionFilter
{
    private readonly string _action;

    /// <summary>Creates the gate for one action vocabulary entry.</summary>
    public RequireClientCapabilityAttribute(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        _action = action;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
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
            context.Result = new ObjectResult(
                new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = "The caller is not authorized for this action.",
                    Detail = $"Action '{_action}' denied by the client capability matrix.",
                })
            { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        await next().ConfigureAwait(false);
    }
}
