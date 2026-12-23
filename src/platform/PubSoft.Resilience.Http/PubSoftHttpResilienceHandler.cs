using Microsoft.Extensions.Logging;

namespace PubSoft.Resilience.Http;

/// <summary>DelegatingHandler applying per-attempt timeout, retry, and circuit breaking per host.</summary>
public sealed class PubSoftHttpResilienceHandler : DelegatingHandler
{
    // CancelAfter accepts at most 0xFFFFFFFE ms (~49.7 days) and throws beyond that.
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(0xFFFFFFFE);

    private readonly HttpResilienceOptions _options;
    private readonly CircuitBreaker? _circuitBreaker;
    private readonly ILogger<PubSoftHttpResilienceHandler>? _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates a handler with its resilience policy and clock used for Retry-After date evaluation.</summary>
    public PubSoftHttpResilienceHandler(
        HttpResilienceOptions options,
        CircuitBreaker? circuitBreaker = null,
        ILogger<PubSoftHttpResilienceHandler>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!_options.IsValid())
            throw new ArgumentException("HTTP resilience options are invalid.", nameof(options));

        _circuitBreaker = circuitBreaker;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal static TimeSpan? GetRetryAfterDelay(HttpResponseMessage response, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(response);
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return delta > TimeSpan.Zero ? delta : null;
        if (retryAfter?.Date is { } date)
        {
            var delay = date - now;
            return delay > TimeSpan.Zero ? delay : null;
        }
        return null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var circuitKey = request.RequestUri?.IdnHost ?? "unknown";
        var circuitLease = _circuitBreaker?.TryAcquireLease(circuitKey);
        if (_circuitBreaker is not null && circuitLease is null)
        {
            var message = _circuitBreaker.GetState(circuitKey) == CircuitBreaker.State.Unavailable
                ? "The HTTP circuit cannot track this host because its state capacity is full."
                : "The HTTP circuit is open.";
            throw new HttpRequestException(message);
        }

        var startedAt = _timeProvider.GetUtcNow();
        // The deadline sources are independent of the caller token on purpose: attribution
        // reads each token's own triggered state when a cancellation surfaces. A linked
        // source cannot tell its own timer apart from the caller, which is why the deadline
        // tokens are timer-only and a separate link carries the combination downstream.
        using var totalDeadline = new CancellationTokenSource();
        // CancelAfter rejects delays beyond the timer range (0xFFFFFFFE ms, about 49.7 days);
        // a deadline that far out is operationally no deadline at all, so the timer simply
        // stays unarmed instead of crashing the request.
        if (_options.Timeout <= MaxTimerDelay)
            totalDeadline.CancelAfter(_options.Timeout);
        using var callerOrTotal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, totalDeadline.Token);

        try
        {
            var attempt = 0;
            while (true)
            {
                attempt++;
                using var attemptDeadline = new CancellationTokenSource();
                if (_options.PerAttemptTimeout <= MaxTimerDelay)
                    attemptDeadline.CancelAfter(_options.PerAttemptTimeout);
                using var attemptCombined = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, totalDeadline.Token, attemptDeadline.Token);

                HttpResponseMessage response;
                try
                {
                    var currentRequest = attempt == 1 ? request : CloneWithoutContent(request);
                    response = await base.SendAsync(currentRequest, attemptCombined.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException exception) when (totalDeadline.IsCancellationRequested)
                {
                    // Deadline evidence wins over caller cancellation: when the caller's own
                    // timeout closely matches the configured budgets, caller-first attribution
                    // would randomly reclassify genuine host timeouts as caller abandonment
                    // and the breaker would never see the outage.
                    RecordFailure(circuitLease);
                    throw new TaskCanceledException("The HTTP request exceeded its total timeout.", exception);
                }
                catch (OperationCanceledException exception) when (attemptDeadline.IsCancellationRequested)
                {
                    if (!cancellationToken.IsCancellationRequested
                        && CanRetry(request) && _options.Retry?.ShouldRetry(exception, attempt, null) == true)
                    {
                        await DelayBeforeRetryAsync(circuitLease, attempt, callerOrTotal.Token, totalDeadline, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    RecordFailure(circuitLease);
                    throw new TaskCanceledException("The HTTP request exceeded its per-attempt timeout.", exception);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException exception)
                {
                    // Stray cancellation: no token fired, so the downstream canceled
                    // spontaneously - unexplained, and counted as host-health failure.
                    if (CanRetry(request) && _options.Retry?.ShouldRetry(exception, attempt, null) == true)
                    {
                        await DelayBeforeRetryAsync(circuitLease, attempt, callerOrTotal.Token, totalDeadline, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    RecordFailure(circuitLease);
                    throw new TaskCanceledException("The HTTP request exceeded its per-attempt timeout.", exception);
                }
                catch (HttpRequestException exception)
                {
                    if (CanRetry(request) && _options.Retry?.ShouldRetry(exception, attempt, null) == true)
                    {
                        _logger?.LogDebug("HTTP resilience retry {Attempt} for {Host} after a connection failure.", attempt, circuitKey);
                        await DelayBeforeRetryAsync(circuitLease, attempt, callerOrTotal.Token, totalDeadline, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    RecordFailure(circuitLease);
                    throw;
                }
                catch
                {
                    RecordFailure(circuitLease);
                    throw;
                }

                if (response.IsSuccessStatusCode)
                {
                    RecordSuccess(circuitLease);
                    return response;
                }

                if (!CanRetry(request)
                    || _options.Retry?.ShouldRetry(null, attempt, (int)response.StatusCode) != true)
                {
                    var status = (int)response.StatusCode;
                    if (status >= 500 || status == 408 || status == 429)
                        RecordFailure(circuitLease);
                    // Other statuses (3xx/4xx) are not host-health evidence in either direction:
                    // counting them as success would let interspersed client errors reset the
                    // failure streak and mask an ongoing outage. The lease is abandoned instead.
                    return response;
                }

                var now = _timeProvider.GetUtcNow();
                var retryAfter = GetRetryAfterDelay(response, now);
                var remainingTotalTimeout = _options.Timeout - (now - startedAt);
                if (retryAfter >= remainingTotalTimeout)
                {
                    RecordFailure(circuitLease);
                    return response;
                }

                response.Dispose();
                _logger?.LogDebug("HTTP resilience retry {Attempt} for {Host} after status {StatusCode}.",
                    attempt, circuitKey, (int)response.StatusCode);
                await DelayBeforeRetryAsync(circuitLease, attempt, callerOrTotal.Token, totalDeadline, cancellationToken, retryAfter).ConfigureAwait(false);
            }
        }
        finally
        {
            // Abandon is idempotent: no effect once the lease was recorded on any outcome path
            // (including the retry-delay timeout, which completes the lease before escaping),
            // while outcomes that neither confirm nor deny host health (caller cancellation,
            // client-error responses) leave it incomplete so the probe slot is released here
            // without affecting the failure streak.
            Abandon(circuitLease);
        }
    }

    private async Task DelayBeforeRetryAsync(
        CircuitBreakerLease? circuitLease,
        int attempt,
        CancellationToken delayToken,
        CancellationTokenSource totalDeadline,
        CancellationToken callerToken,
        TimeSpan? serverMinimumDelay = null)
    {
        var retry = _options.Retry!;
        var delay = retry.GetDelayWithJitter(attempt);
        if (serverMinimumDelay is { } minimum && minimum > delay)
            delay = minimum;
        try
        {
            await Task.Delay(delay, delayToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (totalDeadline.IsCancellationRequested)
        {
            // Same deadline-first attribution as the attempt path: the total budget expiring
            // during the delay is host-health evidence even when the caller also gave up.
            RecordFailure(circuitLease);
            throw new TaskCanceledException("The HTTP request exceeded its total timeout.", exception);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            RecordFailure(circuitLease);
            throw new TaskCanceledException("The HTTP request exceeded its total timeout.", exception);
        }
    }

    private void RecordSuccess(CircuitBreakerLease? lease)
    {
        if (lease is not null)
            _circuitBreaker!.RecordSuccess(lease);
    }

    private void RecordFailure(CircuitBreakerLease? lease)
    {
        if (lease is not null)
            _circuitBreaker!.RecordFailure(lease);
    }

    private void Abandon(CircuitBreakerLease? lease)
    {
        if (lease is not null)
            _circuitBreaker!.Abandon(lease);
    }

    private static bool CanRetry(HttpRequestMessage request)
        => !HttpResilienceRequestExtensions.IsNonRetryable(request)
            && request.Content is null
            && (request.Method == HttpMethod.Get
                || request.Method == HttpMethod.Head
                || request.Method == HttpMethod.Options
                || request.Method == HttpMethod.Trace);

    private static HttpRequestMessage CloneWithoutContent(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy
        };

        foreach (var header in original.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach (var option in original.Options)
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);

        return clone;
    }
}
