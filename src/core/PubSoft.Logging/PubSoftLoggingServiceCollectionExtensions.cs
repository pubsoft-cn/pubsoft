using Microsoft.Extensions.Logging;
using PubSoft.Logging;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Logging registration.</summary>
public static class PubSoftLoggingServiceCollectionExtensions
{
    /// <summary>Registers AppLogger + the MEL provider bridge.</summary>
    public static IServiceCollection AddPubSoftLogging(
        this IServiceCollection services,
        AppLogLevel minLevel = AppLogLevel.Info,
        bool enableJsonSink = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        var sinks = new List<ILogSink> { new ConsoleLogSink() };
        if (enableJsonSink)
            sinks.Add(new JsonLogSink(WriteStandardOutputAsync));

        return services.AddPubSoftLogging(new AppLogger(sinks, minLevel));
    }

    /// <summary>Registers a pre-built AppLogger instance.</summary>
    public static IServiceCollection AddPubSoftLogging(this IServiceCollection services, AppLogger appLogger)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(appLogger);
        services.AddSingleton(appLogger);
        services.AddSingleton<ILoggerProvider, AppLoggerProvider>();
        return services;
    }

    private static async ValueTask WriteStandardOutputAsync(
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken)
    {
        await using var stdout = Console.OpenStandardOutput();
        await stdout.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }
}
