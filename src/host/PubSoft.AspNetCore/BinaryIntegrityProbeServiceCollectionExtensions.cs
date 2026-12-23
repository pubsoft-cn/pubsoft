using PubSoft.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Startup wiring for the binary integrity probe.</summary>
public static class BinaryIntegrityProbeServiceCollectionExtensions
{
    /// <summary>
    /// Probes the given critical contract types against the built provider. Invoke after
    /// building the host and before accepting traffic; a binary mismatch throws instead
    /// of surfacing as per-request failures.
    /// </summary>
    /// <example><code>app.Services.ProbeBinaryIntegrity(typeof(IOutboxPublisher), typeof(IJobExecutor));</code></example>
    public static void ProbeBinaryIntegrity(this IServiceProvider services, params Type[] serviceTypes)
        => BinaryIntegrityProbe.Probe(services, serviceTypes);
}
