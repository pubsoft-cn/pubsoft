using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace PubSoft.AspNetCore;

/// <summary>
/// Auto-mounts <see cref="PubSoftRequestSaveChangesMiddleware"/> at the head of the pipeline
/// when the host calls AddPubSoftRequestSaveChanges - the single registration call wires both
/// service and middleware. Runs the same registration check as UsePubSoftRequestSaveChanges at
/// pipeline build time. The mounted instance is a yielding wrapper: when the host also mounts
/// the middleware explicitly through UsePubSoftRequestSaveChanges, the explicit instance's
/// ordering wins and the auto-mounted instance passes requests through untouched.
/// </summary>
internal sealed class RequestSaveChangesStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => builder =>
        {
            PipelineRegistrationGuard.WarnIfMissing(
                builder,
                "PubSoft request save-changes middleware",
                "PubSoft.AspNetCore.RequestSaveChanges",
                typeof(PubSoftRequestSaveChanges));
            builder.UseMiddleware<AutoMountedRequestSaveChangesMiddleware>(builder);
            next(builder);
        };
}
