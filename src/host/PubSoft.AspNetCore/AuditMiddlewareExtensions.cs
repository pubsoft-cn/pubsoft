using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PubSoft.Registration;

namespace PubSoft.AspNetCore;


/// <summary>Registration for the audit middleware.</summary>
public static class AuditMiddlewareExtensions
{
    /// <summary>
    /// Auto-mounts the audit middleware through an <see cref="IStartupFilter"/> - a single
    /// registration call wires both services and pipeline, so the middleware cannot be
    /// forgotten in <c>Configure</c>. The filter runs the same registration check as
    /// <see cref="UsePubSoftAudit"/> at pipeline build time. For explicit ordering control call
    /// <see cref="UsePubSoftAudit"/> instead; mounting both is safe - the middleware runs once
    /// per request.
    /// </summary>
    public static IServiceCollection AddPubSoftAudit(
        this IServiceCollection services,
        Action<AuditMiddlewareOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AuditMiddlewareOptions();
        configure?.Invoke(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter>(
            new AuditPipelineStartupFilter(options)));
        return services;
    }

    /// <summary>
    /// Adds the audit middleware. Capture flags (<c>CaptureClientIp</c>, <c>CaptureUserAgent</c>,
    /// <c>CaptureActor</c>) default off for privacy; registering with all of them off logs a
    /// startup warning - audit rows then lack the forensic fields. Not needed when
    /// <see cref="AddPubSoftAudit"/> was called - that auto-mounts the middleware.
    /// </summary>
    [RequiresServices(typeof(PubSoft.Auditing.IAuditScope), typeof(PubSoft.Auditing.IAuditSnapshotSink))]
    public static IApplicationBuilder UsePubSoftAudit(
        this IApplicationBuilder app,
        AuditMiddlewareOptions? options = null)
    {
        var effective = options ?? new AuditMiddlewareOptions();
        CheckAndWarn(app, effective);
        return options is null
            ? app.UseMiddleware<AuditMiddleware>()
            : app.UseMiddleware<AuditMiddleware>(options);
    }

    internal static void CheckAndWarn(IApplicationBuilder app, AuditMiddlewareOptions options)
    {
        // Fail-loud registration check: the middleware resolves the audit pipeline per request
        // from RequestServices, outside ValidateOnBuild reach - a missing IAuditScope or
        // IAuditSnapshotSink otherwise degrades auditing to a silent no-op for weeks.
        PipelineRegistrationGuard.WarnIfMissing(
            app,
            "PubSoft audit middleware",
            "PubSoft.AspNetCore.AuditMiddleware",
            typeof(PubSoft.Auditing.IAuditScope),
            typeof(PubSoft.Auditing.IAuditSnapshotSink));
        if (!options.CaptureClientIp && !options.CaptureUserAgent && !options.CaptureActor)
            app.ApplicationServices.GetService<ILoggerFactory>()
                ?.CreateLogger("PubSoft.AspNetCore.AuditMiddleware")
                .LogWarning(
                    "PubSoft audit middleware registered with all capture flags off " +
                    "(CaptureClientIp/CaptureUserAgent/CaptureActor) - audit rows will lack " +
                    "client IP, user agent and actor. Set the flags explicitly to collect " +
                    "forensic fields, or keep them off for a privacy-minimal audit.");
    }
}
