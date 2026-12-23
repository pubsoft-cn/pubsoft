using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Resilience;
using PubSoft.Tokens;

namespace PubSoft.Scheduling.Http;

/// <summary>HTTP executor with retry + circuit-breaker per host.</summary>
public sealed class ResilientExecutor : IJobExecutor
{
    private readonly HttpExecutionSupport _http;
    private readonly CircuitBreaker _circuitBreaker;
    private readonly ILogger<ResilientExecutor>? _logger;

    /// <summary>Creates the executor.</summary>
    public ResilientExecutor(
        IHttpClientFactory httpClientFactory,
        IOptions<HttpExecutorOptions> options,
        CircuitBreaker circuitBreaker,
        ITokenProvider? tokenProvider = null,
        ILogger<ResilientExecutor>? logger = null)
    {
        _http = new HttpExecutionSupport(httpClientFactory, options, tokenProvider, logger);
        _circuitBreaker = circuitBreaker ?? throw new ArgumentNullException(nameof(circuitBreaker));
        _logger = logger;
    }

    /// <inheritdoc />
    public string Type => "Http.Resilient";

    /// <inheritdoc />
    public async Task<JobResult> ExecuteAsync(ScheduledJob job, JobExecutionContext executionContext, CancellationToken cancellationToken)
    {
        if (!_http.TryReadConfig(job, out var config, out var uri, out var method))
            return new JobResult { Success = false, ErrorMessage = "Invalid HttpExecutorConfig" };

        cancellationToken.ThrowIfCancellationRequested();
        var circuitKey = HttpExecutionSupport.GetCircuitKey(uri);
        var circuitLease = _circuitBreaker.TryAcquireLease(circuitKey);
        if (circuitLease is null)
        {
            var errorMessage = _circuitBreaker.GetState(circuitKey) == CircuitBreaker.State.Unavailable
                ? "circuit host capacity reached"
                : "circuit open";
            return new JobResult { Success = false, ErrorMessage = errorMessage };
        }

        var stopwatch = Stopwatch.StartNew();
        var retries = config.Retry;
        var attemptNumber = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attemptNumber++;
                var attempt = await _http.SendAsync(config, uri, method, cancellationToken).ConfigureAwait(false);
                if (attempt.Success)
                {
                    RecordCircuitOutcome(circuitLease, attempt);
                    return ToJobResult(attempt, stopwatch.Elapsed);
                }

                if (retries is null
                    || !config.AllowUnsafeRetries && !IsSafeToRetry(method, config.Body)
                    || !retries.ShouldRetry(attempt.Exception, attemptNumber, attempt.StatusCode == 0 ? null : attempt.StatusCode))
                {
                    RecordCircuitOutcome(circuitLease, attempt);
                    return ToJobResult(attempt, stopwatch.Elapsed);
                }

                var delay = retries.GetDelay(attemptNumber);
                _logger?.LogDebug("HTTP scheduler retry {Attempt} after {DelayMs} ms.", attemptNumber, delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Abandon is idempotent: outcomes recorded on the exit paths complete the lease,
            // while outcomes carrying no host-health evidence (client-error statuses, client-side
            // validation failures, caller cancellation) leave it incomplete so any half-open
            // probe slot is released here without affecting the failure streak.
            _circuitBreaker.Abandon(circuitLease);
        }
    }

    // The circuit is keyed by host and shared across jobs, so only host-health evidence may be
    // recorded: transport failures and timeouts did not get a response in time, 5xx/408/429 are
    // server-side failure signals, and any 2xx proves the host processed the request (even when
    // the status is not the one the job expected). Everything else - client-error statuses and
    // client-side validation failures that never contacted the host - is job-level information
    // and must neither open the circuit nor reset an ongoing failure streak.
    private void RecordCircuitOutcome(CircuitBreakerLease lease, HttpAttemptResult attempt)
    {
        var status = attempt.StatusCode;
        if (status == 0)
        {
            if (attempt.Exception is OperationCanceledException or HttpRequestException)
                _circuitBreaker.RecordFailure(lease);
            return;
        }

        if (status >= 500 || status is 408 or 429)
        {
            _circuitBreaker.RecordFailure(lease);
            return;
        }

        if (status is >= 200 and < 300)
            _circuitBreaker.RecordSuccess(lease);
    }

    private static JobResult ToJobResult(HttpAttemptResult attempt, TimeSpan elapsed)
        => new()
        {
            Success = attempt.Success,
            StatusCode = attempt.StatusCode,
            DelayMs = (int)elapsed.TotalMilliseconds,
            ErrorMessage = attempt.ErrorMessage
        };

    private static bool IsSafeToRetry(HttpMethod method, string? body)
        => string.IsNullOrEmpty(body)
            && (method == HttpMethod.Get
                || method == HttpMethod.Head
                || method == HttpMethod.Options
                || method == HttpMethod.Trace);
}