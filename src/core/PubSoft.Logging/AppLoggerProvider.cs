using Microsoft.Extensions.Logging;

namespace PubSoft.Logging;

/// <summary>Microsoft.Extensions.Logging provider bridging ILogger into <see cref="AppLogger"/>.</summary>
public sealed class AppLoggerProvider(AppLogger appLogger) : ILoggerProvider
{
    private readonly AppLogger _appLogger = appLogger ?? throw new ArgumentNullException(nameof(appLogger));

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
        => new AppLoggerAdapter(categoryName, _appLogger);

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

internal sealed class AppLoggerAdapter(string categoryName, AppLogger appLogger) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        => state is IEnumerable<KeyValuePair<string, object?>> properties
            ? LogContext.PushProperties(properties)
            : null;

    public bool IsEnabled(LogLevel logLevel)
        => logLevel != LogLevel.None && MapLevel(logLevel) >= appLogger.GetEffectiveMinLevel(categoryName);

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel) || formatter is null)
            return;

        try
        {
            var message = formatter(state, exception);
            var context = LogContext.GetCurrentContext();
            if (eventId.Id != 0)
            {
                var enriched = context is null
                    ? new Dictionary<string, object?>(StringComparer.Ordinal)
                    : new Dictionary<string, object?>(context, StringComparer.Ordinal);
                enriched["EventId"] = eventId.Id;
                if (!string.IsNullOrWhiteSpace(eventId.Name))
                    enriched["EventName"] = eventId.Name;
                context = enriched;
            }

            appLogger.Log(MapLevel(logLevel), categoryName, message, exception?.ToString(), context: context);
        }
        catch // pubsoft:exempt PUBSOFT041 "logger must never crash the host application"
        {
        }
    }

    private static AppLogLevel MapLevel(LogLevel logLevel) => logLevel switch
    {
        LogLevel.Trace => AppLogLevel.Trace,
        LogLevel.Debug => AppLogLevel.Debug,
        LogLevel.Information => AppLogLevel.Info,
        LogLevel.Warning => AppLogLevel.Warn,
        LogLevel.Error => AppLogLevel.Error,
        LogLevel.Critical => AppLogLevel.Fatal,
        _ => AppLogLevel.Info
    };
}
