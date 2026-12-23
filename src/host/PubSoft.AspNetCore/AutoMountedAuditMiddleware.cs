using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.AspNetCore;

/// <summary>
/// Auto-mounted audit middleware that yields to an explicit <c>UsePubSoftAudit</c> mount. The
/// startup filter prepends this instance at the head of the pipeline with the Add-time options;
/// without a yield mechanism that head instance would always run first and the explicit mount -
/// the host's actual configuration - would be skipped as a duplicate. The explicit mount marks
/// <see cref="IApplicationBuilder.Properties"/> at pipeline build time, so by the first request
/// this wrapper knows whether to pass through untouched.
/// </summary>
internal sealed class AutoMountedAuditMiddleware
{
    private readonly RequestDelegate _next;
    private readonly AuditMiddleware _inner;
    private readonly IApplicationBuilder _pipeline;

    public AutoMountedAuditMiddleware(
        RequestDelegate next,
        AuditMiddlewareOptions options,
        IApplicationBuilder pipeline,
        TimeProvider? timeProvider = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _inner = new AuditMiddleware(next, options, timeProvider);
    }

    /// <summary>Passes through when an explicit mount exists; otherwise runs the audit capture.</summary>
    public Task InvokeAsync(HttpContext context)
        => _pipeline.Properties.ContainsKey(AuditMiddlewareExtensions.ExplicitMountPropertyKey)
            ? _next(context)
            : _inner.InvokeAsync(context);
}
