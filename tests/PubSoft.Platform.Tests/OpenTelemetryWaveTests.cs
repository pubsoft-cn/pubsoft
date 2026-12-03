using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.Monitoring;
using PubSoft.Monitoring.OpenTelemetry;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OpenTelemetryWaveTests
{
    [Fact]
    public void RegistrationRequiresServiceNameAndSafeOtlpEndpoint()
    {
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddPubSoftOpenTelemetry(_ => { }));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddPubSoftOpenTelemetry(options =>
        {
            options.ServiceName = "demo-app";
            options.OtlpEndpoint = new Uri("grpc://collector:4317");
        }));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddPubSoftOpenTelemetry(options =>
        {
            options.ServiceName = "demo-app";
            options.AdditionalMeters = ["a", "a"];
        }));
    }

    [Fact]
    public void RegistrationWiresPubSoftMetricsAndOptionalInstrumentationWithoutExporterByDefault()
    {
        var services = new ServiceCollection();
        services.AddPubSoftOpenTelemetry(options =>
        {
            options.ServiceName = "demo-app";
            options.ServiceVersion = "1.0.0";
            options.IncludeAspNetCoreTraceInstrumentation = true;
            options.IncludeHttpClientTraceInstrumentation = true;
            options.AdditionalMeters.Add("Demo.Meter");
            options.AdditionalActivitySources.Add("Demo.Source");
        });

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<MonitoringMetrics>());
    }

    [Fact]
    public void RegistrationRejectsNullSourceLists()
    {
        Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddPubSoftOpenTelemetry(options =>
            {
                options.ServiceName = "demo-app";
                options.AdditionalMeters = null!;
            }));
    }

    [Fact]
    public async Task RegistrationSnapshotsMutableOptionsBeforeHostStarts()
    {
        PubSoftOpenTelemetryOptions? configuredOptions = null;
        using var host = new HostBuilder()
            .ConfigureServices(services => services.AddPubSoftOpenTelemetry(options =>
            {
                options.ServiceName = "demo-app";
                configuredOptions = options;
            }))
            .Build();

        configuredOptions!.ServiceName = null;
        configuredOptions.AdditionalMeters = null!;
        configuredOptions.AdditionalActivitySources = null!;

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void AbsoluteHttpOtlpEndpointIsAcceptedAsExplicitExportOptIn()
    {
        var services = new ServiceCollection();
        services.AddPubSoftOpenTelemetry(options =>
        {
            options.ServiceName = "demo-app";
            options.OtlpEndpoint = new Uri("http://localhost:4317");
        });

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<MonitoringMetrics>());
    }
}
