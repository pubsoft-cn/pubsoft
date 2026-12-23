using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.AspNetCore;

/// <summary>
/// Auto-mounted save-changes middleware that yields to an explicit
/// <c>UsePubSoftRequestSaveChanges</c> mount. The startup filter prepends this instance at the
/// head of the pipeline; without a yield mechanism that head instance would always run first
/// and the explicit mount - the host's chosen pipeline position - would be skipped as a
/// duplicate. The explicit mount marks <see cref="IApplicationBuilder.Properties"/> at pipeline
/// build time, so by the first request this wrapper knows whether to pass through untouched.
/// </summary>
internal sealed class AutoMountedRequestSaveChangesMiddleware
{
    private readonly RequestDelegate _next;
    private readonly PubSoftRequestSaveChangesMiddleware _inner;
    private readonly IApplicationBuilder _pipeline;

    public AutoMountedRequestSaveChangesMiddleware(RequestDelegate next, IApplicationBuilder pipeline)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _inner = new PubSoftRequestSaveChangesMiddleware(next);
    }

    /// <summary>Passes through when an explicit mount exists; otherwise runs the save-changes boundary.</summary>
    public Task InvokeAsync(HttpContext context)
        => _pipeline.Properties.ContainsKey(PubSoftRequestSaveChangesExtensions.ExplicitMountPropertyKey)
            ? _next(context)
            : _inner.InvokeAsync(context);
}
