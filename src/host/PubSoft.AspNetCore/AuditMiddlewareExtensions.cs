using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PubSoft.AspNetCore;
using PubSoft.Registration;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Registration for the audit middleware.</summary>
public static class AuditMiddlewareExtensions
{
    /// <summary>
    /// <see cref="IApplicationBuilder.Properties"/> key an explicit <see cref="UsePubSoftAudit"/>
    /// mount sets at pipeline build time. The auto-mounted instance checks it per request and
    /// yields, so the explicit mount's options and ordering always take precedence.
    /// </summary>
    internal const string ExplicitMountPropertyKey = "PubSoft.Audit.ExplicitMount";

    /// <summary>
    /// Auto-mounts the audit middleware through an <see cref="IStartupFilter"/> - a single
    /// registration call wires both services and pipeline, so the middleware cannot be
    /// forgotten in <c>Configure</c>. The filter runs the same registration check as
    /// <see cref="UsePubSoftAudit"/> at pipeline build time. For explicit ordering or options
    /// control call <see cref="UsePubSoftAudit"/> in <c>Configure</c>: the explicit mount takes
    /// precedence and the auto-mounted instance yields, so the middleware still runs once per
    /// request - with the explicit configuration.
    /// </summary>
    public static IServiceCollection AddPubSoftAudit(
        this IServiceCollection services,
        Action<AuditMiddlewareOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AuditMiddlewareOptions();
        configure?.Invoke(options);
        // The configured instance is shared so a parameterless UsePubSoftAudit mount can
        // inherit it - without the shared instance the explicit mount used to win with
        // all-default options, silently discarding the configured capture flags.
        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter>(
            new AuditPipelineStartupFilter(options)));
        return services;
    }

    /// <summary>
    /// Adds the audit middleware. Capture flags (<c>CaptureClientIp</c>, <c>CaptureUserAgent</c>,
    /// <c>CaptureActor</c>) default off for privacy; registering with all of them off logs a
    /// startup warning - audit rows then lack the forensic fields. Not needed when
    /// <see cref="AddPubSoftAudit"/> was called - that auto-mounts the middleware. When both are
    /// used, this explicit mount wins: its options and pipeline position apply, and the
    /// auto-mounted instance passes requests through.
    /// </summary>
    [RequiresServices(typeof(PubSoft.Auditing.IAuditScope), typeof(PubSoft.Auditing.IAuditSnapshotSink))]
    public static IApplicationBuilder UsePubSoftAudit(
        this IApplicationBuilder app,
        AuditMiddlewareOptions? options = null)
    {
        // A parameterless explicit mount inherits the instance configured through
        // AddPubSoftAudit when one is registered; passing an explicit instance always wins.
        var inherited = options is null
            ? app.ApplicationServices.GetService<AuditMiddlewareOptions>()
            : null;
        var effective = options ?? inherited ?? new AuditMiddlewareOptions();
        CheckAndWarn(app, effective);
        app.Properties[ExplicitMountPropertyKey] = true;
        return app.UseMiddleware<AuditMiddleware>(effective);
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
