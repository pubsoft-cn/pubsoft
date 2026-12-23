namespace PubSoft.Monitoring;

/// <summary>Runs health checks concurrently with a timeout and concurrency cap.</summary>
public sealed class ParallelHealthCheckAggregator
{
    private readonly IReadOnlyList<IAppHealthCheck> _checks;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _concurrencyGate;

    /// <summary>Creates the aggregator.</summary>
    public ParallelHealthCheckAggregator(
        IEnumerable<IAppHealthCheck> checks,
        TimeSpan? timeout = null,
        int maxConcurrency = 8)
    {
        ArgumentNullException.ThrowIfNull(checks);
        _checks = checks.ToArray();
        if (_checks.Any(check => check is null))
            throw new ArgumentException("Health checks cannot contain null entries.", nameof(checks));

        _timeout = timeout ?? TimeSpan.FromSeconds(3);
        if (_timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (maxConcurrency <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency));

        _concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    /// <summary>Runs all checks concurrently.</summary>
    public async Task<IReadOnlyList<(string Name, AppHealthCheckResult Result)>> CheckAllAsync(
        CancellationToken cancellationToken = default)
    {
        var tasks = _checks.Select(check => ExecuteCheckAsync(check, cancellationToken)).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>Aggregated worst-case status.</summary>
    public async Task<AppHealthStatus> GetOverallStatusAsync(CancellationToken cancellationToken = default)
    {
        var results = await CheckAllAsync(cancellationToken).ConfigureAwait(false);
        if (results.Any(result => result.Result.Status == AppHealthStatus.Unhealthy))
            return AppHealthStatus.Unhealthy;
        if (results.Any(result => result.Result.Status == AppHealthStatus.Degraded))
            return AppHealthStatus.Degraded;
        return AppHealthStatus.Healthy;
    }

    private async Task<(string Name, AppHealthCheckResult Result)> ExecuteCheckAsync(
        IAppHealthCheck check,
        CancellationToken cancellationToken)
    {
        await _concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        // DeadlineScope gives exact caller/deadline attribution and never crashes on
        // out-of-timer-range configuration; the scope must outlive the check task, so it
        // travels into the completion continuation instead of a using declaration.
        var scope = PubSoft.Resilience.DeadlineScope.Create(_timeout, cancellationToken);
        var timeoutToken = scope.Token;
        Task<AppHealthCheckResult> checkTask;
        try
        {
            checkTask = check.CheckAsync(timeoutToken).AsTask();
        }
        catch (Exception exception)
        {
            scope.Dispose();
            _concurrencyGate.Release();
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
                throw;
            return (check.Name, AppHealthCheckResult.Unhealthy("Health check failed."));
        }

        _ = ReleaseConcurrencyWhenCompletedAsync(checkTask, scope); // pubsoft:exempt PUBSOFT062 "check task failure is captured in its result entry; the helper only performs cleanup"
        try
        {
            var result = await checkTask.WaitAsync(timeoutToken).ConfigureAwait(false);
            if (!Enum.IsDefined(result.Status))
                result = AppHealthCheckResult.Unhealthy("Health check returned an invalid status.");
            return (check.Name, result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && scope.DeadlineFired)
        {
            return (check.Name, AppHealthCheckResult.Unhealthy("Health check timed out."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return (check.Name, AppHealthCheckResult.Unhealthy("Health check failed."));
        }
    }

    private async Task ReleaseConcurrencyWhenCompletedAsync(
        Task checkTask,
        PubSoft.Resilience.DeadlineScope scope)
    {
        try
        {
            await checkTask.ConfigureAwait(false);
        }
        catch (Exception) // pubsoft:exempt PUBSOFT041 "check task failure is captured in its result entry, not rethrown here"
        {
        }
        finally
        {
            scope.Dispose();
            _concurrencyGate.Release();
        }
    }
}