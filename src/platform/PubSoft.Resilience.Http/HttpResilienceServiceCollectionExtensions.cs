using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PubSoft.Resilience;
using PubSoft.Resilience.Http;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>HttpClient resilience registration.</summary>
public static class HttpResilienceServiceCollectionExtensions
{
    /// <summary>Adds the resilience handler with default options.</summary>
    public static IHttpClientBuilder AddPubSoftHttpResilience(this IHttpClientBuilder builder)
        => builder.AddPubSoftHttpResilience(configure: null);

    /// <summary>Adds the resilience handler with configured options.</summary>
    public static IHttpClientBuilder AddPubSoftHttpResilience(
        this IHttpClientBuilder builder,
        Action<HttpResilienceOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new HttpResilienceOptions();
        configure?.Invoke(options);
        if (!options.IsValid())
            throw new ArgumentException("HTTP resilience options are invalid.", nameof(configure));

        options.Retry = options.Retry is null
            ? null
            : new RetryPolicy
            {
                MaxRetries = options.Retry.MaxRetries,
                InitialDelay = options.Retry.InitialDelay,
                JitterRatio = options.Retry.JitterRatio,
                RetryOnTimeout = options.Retry.RetryOnTimeout,
                RetryOn5xx = options.Retry.RetryOn5xx,
                RetryOnRequestTimeout = options.Retry.RetryOnRequestTimeout,
                RetryOnTooManyRequests = options.Retry.RetryOnTooManyRequests,
                RetryOnConnectionFailure = options.Retry.RetryOnConnectionFailure
            };
        options.CircuitBreaker = options.CircuitBreaker is null
            ? null
            : new CircuitBreakerOptions
            {
                Mode = options.CircuitBreaker.Mode,
                FailureThreshold = options.CircuitBreaker.FailureThreshold,
                FailureRatio = options.CircuitBreaker.FailureRatio,
                MinimumThroughput = options.CircuitBreaker.MinimumThroughput,
                SamplingDuration = options.CircuitBreaker.SamplingDuration,
                OpenTimeout = options.CircuitBreaker.OpenTimeout
            };

        var circuitBreaker = options.CircuitBreaker is null
            ? null
            : new CircuitBreaker { Options = options.CircuitBreaker };

        builder.ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        builder.AddHttpMessageHandler(provider => new PubSoftHttpResilienceHandler(
            options,
            circuitBreaker,
            provider.GetService<ILogger<PubSoftHttpResilienceHandler>>(),
            provider.GetService<TimeProvider>()));
        return builder;
    }

    /// <summary>
    /// Binds <see cref="HttpResilienceOptions"/> from <see cref="IConfigurationSection"/> and registers the resilience handler.
    /// Kept for compatibility with the older <c>AddWireResilience(section)</c> usage.
    /// </summary>
    public static IHttpClientBuilder AddPubSoftHttpResilience(
        this IHttpClientBuilder builder,
        IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(section);
        return builder.AddPubSoftHttpResilience(o => BindHttpResilienceOptions(section, o));
    }

    /// <summary>
    /// Explicit per-key binding (the reflection-based configuration binder is not AOT-safe). Timeouts use
    /// flattened millisecond keys (<c>TimeoutMs</c>, <c>Retry:InitialDelayMs</c>, ...); unknown keys are ignored.
    /// </summary>
    internal static void BindHttpResilienceOptions(IConfiguration section, HttpResilienceOptions options)
    {
        if (int.TryParse(section["TimeoutMs"], out var t)) options.Timeout = TimeSpan.FromMilliseconds(t);
        if (int.TryParse(section["PerAttemptTimeoutMs"], out var pat)) options.PerAttemptTimeout = TimeSpan.FromMilliseconds(pat);
        if (int.TryParse(section["Retry:MaxRetries"], out var mr)) { options.Retry ??= new(); options.Retry.MaxRetries = mr; }
        if (int.TryParse(section["Retry:InitialDelayMs"], out var idl)) { options.Retry ??= new(); options.Retry.InitialDelay = TimeSpan.FromMilliseconds(idl); }
        if (double.TryParse(section["Retry:JitterRatio"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var jr)) { options.Retry ??= new(); options.Retry.JitterRatio = jr; }
        if (bool.TryParse(section["Retry:RetryOnTimeout"], out var rt)) { options.Retry ??= new(); options.Retry.RetryOnTimeout = rt; }
        if (bool.TryParse(section["Retry:RetryOn5xx"], out var r5)) { options.Retry ??= new(); options.Retry.RetryOn5xx = r5; }
        if (bool.TryParse(section["Retry:RetryOnRequestTimeout"], out var rrt)) { options.Retry ??= new(); options.Retry.RetryOnRequestTimeout = rrt; }
        if (bool.TryParse(section["Retry:RetryOnTooManyRequests"], out var rtmr)) { options.Retry ??= new(); options.Retry.RetryOnTooManyRequests = rtmr; }
        if (bool.TryParse(section["Retry:RetryOnConnectionFailure"], out var rcf)) { options.Retry ??= new(); options.Retry.RetryOnConnectionFailure = rcf; }
        if (Enum.TryParse<CircuitBreakerMode>(section["CircuitBreaker:Mode"], ignoreCase: true, out var mode)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.Mode = mode; }
        if (int.TryParse(section["CircuitBreaker:FailureThreshold"], out var ft)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.FailureThreshold = ft; }
        if (double.TryParse(section["CircuitBreaker:FailureRatio"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fr)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.FailureRatio = fr; }
        if (int.TryParse(section["CircuitBreaker:MinimumThroughput"], out var mt)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.MinimumThroughput = mt; }
        if (int.TryParse(section["CircuitBreaker:SamplingDurationMs"], out var sd)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.SamplingDuration = TimeSpan.FromMilliseconds(sd); }
        if (int.TryParse(section["CircuitBreaker:OpenTimeoutMs"], out var ot)) { options.CircuitBreaker ??= new(); options.CircuitBreaker.OpenTimeout = TimeSpan.FromMilliseconds(ot); }
    }
}
