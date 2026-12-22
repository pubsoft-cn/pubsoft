using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PubSoft.Monitoring;

/// <summary>Writes every collected posture entry to the log once at startup -- warnings are visible
/// even when no diagnostics endpoint is mapped.</summary>
public sealed class StartupDiagnosticsHostedService(
    IEnumerable<IStartupDiagnostics> providers,
    ILogger<StartupDiagnosticsHostedService> logger) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in CollectIsolated())
        {
            switch (entry.Status)
            {
                case StartupDiagnosticsStatus.Error:
                    logger.LogError("[startup:{Area}] {Detail}", entry.Area, entry.Detail);
                    break;
                case StartupDiagnosticsStatus.Warning:
                    logger.LogWarning("[startup:{Area}] {Detail}", entry.Area, entry.Detail);
                    break;
                case StartupDiagnosticsStatus.Ok:
                    logger.LogInformation("[startup:{Area}] {Detail}", entry.Area, entry.Detail);
                    break;
                default:
                    logger.LogError("[startup:{Area}] Diagnostics provider returned invalid status {Status}.",
                        entry.Area, entry.Status);
                    break;
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private IEnumerable<StartupDiagnosticsEntry> CollectIsolated()
    {
        var all = new List<StartupDiagnosticsEntry>();
        foreach (var provider in providers)
            all.AddRange(Isolated(provider));
        return all;

        static IEnumerable<StartupDiagnosticsEntry> Isolated(IStartupDiagnostics provider)
        {
            try
            {
                // Materialize inside the try: Collect() is typically a lazy iterator, so the
                // provider body (and any service resolution it triggers) executes during
                // enumeration -- returning the cold iterator here would leak those failures
                // past the isolation boundary and crash startup, defeating the aggregation.
                return provider.Collect().ToList();
            }
            catch (Exception ex)
            {
                return [new StartupDiagnosticsEntry(provider.GetType().Name,
                    StartupDiagnosticsStatus.Error,
                    $"diagnostics provider threw: {ex.GetType().Name}")];
            }
        }
    }
}
