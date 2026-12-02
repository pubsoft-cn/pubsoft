using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace PubSoft.AspNetCore;

/// <summary>
/// Fail-loud registration check for pipeline features that resolve dependencies per request
/// from RequestServices, outside ValidateOnBuild reach - a missing registration otherwise
/// degrades the feature to a silent no-op for weeks. Shared by Use* extensions and the
/// IStartupFilter auto-mounts.
/// </summary>
internal static class PipelineRegistrationGuard
{
    /// <summary>Logs a warning naming <paramref name="feature"/> when any required service is missing.</summary>
    public static void WarnIfMissing(
        IApplicationBuilder app,
        string feature,
        string loggerCategory,
        params Type[] requiredServices)
    {
        var inspector = app.ApplicationServices.GetService<IServiceProviderIsService>();
        if (inspector is null)
            return;

        var missing = requiredServices.Where(type => !inspector.IsService(type)).ToArray();
        if (missing.Length == 0)
            return;

        app.ApplicationServices.GetService<ILoggerFactory>()
            ?.CreateLogger(loggerCategory)
            .LogWarning(
                "{Feature} is in the pipeline but {MissingServices} are not registered - the feature " +
                "is a silent no-op. Register the missing services or remove it from the pipeline.",
                feature,
                string.Join(", ", missing.Select(type => type.Name)));
    }
}
