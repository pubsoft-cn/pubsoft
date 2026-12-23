using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PubSoft.Monitoring;
using PubSoft.Monitoring.OpenTelemetry;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>OpenTelemetry registration for PubSoft monitoring signals.</summary>
public static class OpenTelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Registers OpenTelemetry with the PubSoft monitoring meter, bounded explicit source/meter additions,
    /// optional ASP.NET Core/HTTP client trace instrumentation, and an OTLP exporter only when
    /// <see cref="PubSoftOpenTelemetryOptions.OtlpEndpoint"/> is configured.
    /// </summary>
    public static IServiceCollection AddPubSoftOpenTelemetry(
        this IServiceCollection services,
        Action<PubSoftOpenTelemetryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new PubSoftOpenTelemetryOptions();
        configure(options);
        if (!options.IsValid(out var error))
            throw new ArgumentException(error, nameof(configure));

        var registrationOptions = Snapshot(options);
        services.AddPubSoftMonitoringMetrics();
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: registrationOptions.ServiceName!,
                serviceVersion: registrationOptions.ServiceVersion))
            .WithMetrics(metrics => ConfigureMetrics(metrics, registrationOptions))
            .WithTracing(tracing => ConfigureTracing(tracing, registrationOptions));
        return services;
    }

    private static PubSoftOpenTelemetryOptions Snapshot(PubSoftOpenTelemetryOptions options)
        => new()
        {
            ServiceName = options.ServiceName,
            ServiceVersion = options.ServiceVersion,
            OtlpEndpoint = options.OtlpEndpoint,
            IncludeAspNetCoreTraceInstrumentation = options.IncludeAspNetCoreTraceInstrumentation,
            IncludeHttpClientTraceInstrumentation = options.IncludeHttpClientTraceInstrumentation,
            AdditionalMeters = [.. options.AdditionalMeters],
            AdditionalActivitySources = [.. options.AdditionalActivitySources]
        };

    private static void ConfigureMetrics(MeterProviderBuilder metrics, PubSoftOpenTelemetryOptions options)
    {
        metrics.AddMeter(MonitoringMetrics.MeterName);
        foreach (var meter in options.AdditionalMeters)
            metrics.AddMeter(meter);
        if (options.OtlpEndpoint is not null)
            metrics.AddOtlpExporter(exporter => exporter.Endpoint = options.OtlpEndpoint);
    }

    private static void ConfigureTracing(TracerProviderBuilder tracing, PubSoftOpenTelemetryOptions options)
    {
        foreach (var source in options.AdditionalActivitySources)
            tracing.AddSource(source);
        if (options.IncludeAspNetCoreTraceInstrumentation)
            tracing.AddAspNetCoreInstrumentation();
        if (options.IncludeHttpClientTraceInstrumentation)
            tracing.AddHttpClientInstrumentation();
        if (options.OtlpEndpoint is not null)
            tracing.AddOtlpExporter(exporter => exporter.Endpoint = options.OtlpEndpoint);
    }
}
