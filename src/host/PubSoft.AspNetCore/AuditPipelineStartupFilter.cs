using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace PubSoft.AspNetCore;

/// <summary>
/// Auto-mounts <see cref="AuditMiddleware"/> at the head of the pipeline when the host calls
/// AddPubSoftAudit - the single registration call wires both services and middleware. Runs the
/// same registration check as UsePubSoftAudit at pipeline build time.
/// </summary>
internal sealed class AuditPipelineStartupFilter(AuditMiddlewareOptions options) : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => builder =>
        {
            AuditMiddlewareExtensions.CheckAndWarn(builder, options);
            builder.UseMiddleware<AuditMiddleware>(options);
            next(builder);
        };
}
