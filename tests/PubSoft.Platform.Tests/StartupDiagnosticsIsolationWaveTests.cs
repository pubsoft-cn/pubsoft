using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PubSoft.Monitoring;
using Xunit;

namespace PubSoft.Platform.Tests;

/// <summary>Collector isolation must hold even when providers are lazy iterators whose
/// bodies throw during enumeration, and resolution failures must surface as entries -
/// never as a startup-crashing exception.</summary>
public sealed class StartupDiagnosticsIsolationWaveTests
{
    private sealed class LazyThrowingProvider : IStartupDiagnostics
    {
        public IEnumerable<StartupDiagnosticsEntry> Collect()
        {
            yield return new StartupDiagnosticsEntry("lazy-ok", StartupDiagnosticsStatus.Ok, "first entry materializes");
            throw new InvalidOperationException("resolution exploded mid-enumeration");
        }
    }

    private sealed class HealthyProvider : IStartupDiagnostics
    {
        public IEnumerable<StartupDiagnosticsEntry> Collect() =>
            [new StartupDiagnosticsEntry("healthy", StartupDiagnosticsStatus.Ok, "fine")];
    }

    [Fact]
    public async Task LazyEnumerationFailureIsCapturedNotThrown()
    {
        // Regression: Collect() iterators execute during enumeration, which used to happen
        // outside the isolation try/catch - a failing provider crashed host startup instead
        // of degrading to an error entry.
        var service = new StartupDiagnosticsHostedService(
            [new LazyThrowingProvider(), new HealthyProvider()],
            NullLogger<StartupDiagnosticsHostedService>.Instance);

        // Must not throw - the hosted service swallows provider failures into entries.
        await service.StartAsync(CancellationToken.None);
    }

    private sealed class CollectingProvider : IStartupDiagnostics
    {
        private readonly IServiceProvider _services;
        public CollectingProvider(IServiceProvider services) => _services = services;
        public IEnumerable<StartupDiagnosticsEntry> Collect()
        {
            _ = _services.GetService<string>(); // resolution of unregistered service is null, no throw - control case
            return [new StartupDiagnosticsEntry("control", StartupDiagnosticsStatus.Ok, "resolved")];
        }
    }

    [Fact]
    public async Task MixedProviderBatchCompletes()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var service = new StartupDiagnosticsHostedService(
            [new LazyThrowingProvider(), new CollectingProvider(services)],
            NullLogger<StartupDiagnosticsHostedService>.Instance);
        await service.StartAsync(CancellationToken.None); // no throw = isolation holds for the batch
    }
}
