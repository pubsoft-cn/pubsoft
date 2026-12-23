using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.AspNetCore;

/// <summary>
/// Auto-mounts <see cref="AuditMiddleware"/> at the head of the pipeline when the host calls
/// AddPubSoftAudit - the single registration call wires both services and middleware. Runs the
/// same registration check as UsePubSoftAudit at pipeline build time. The mounted instance is a
/// yielding wrapper: when the host also mounts the middleware explicitly through
/// UsePubSoftAudit, the explicit instance (its options and ordering) wins and the auto-mounted
/// instance passes requests through untouched.
/// </summary>
internal sealed class AuditPipelineStartupFilter(AuditMiddlewareOptions options) : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => builder =>
        {
            AuditMiddlewareExtensions.CheckAndWarn(builder, options);
            builder.UseMiddleware<AutoMountedAuditMiddleware>(options, builder);
            next(builder);
        };
}
