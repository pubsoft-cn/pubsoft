using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PubSoft.Edge;


/// <summary>
/// Edge rate-limit middleware -- install before <see cref="EdgeGatewayMiddleware"/>.
///
/// Partitions by clientId + scheme + method:
/// - total limit: clientId + scheme, returns a rate-limit response when exceeded
/// - failure limit: counts only auth failures/handler errors, blocks probing
///
/// The path is supplied to the middleware and must match UseEdgeGateway.
/// </summary>
public sealed class EdgeRateLimitMiddleware : IDisposable
{
    private readonly RequestDelegate _next;
    private readonly TimeProvider _timeProvider;
    private readonly string _path;
    private readonly EdgeRateLimitOptions _options;
    private readonly bool _pseudoPathsEnabled;
    private readonly ConcurrentDictionary<string, EdgeRateCounter> _totalCounters = new();
    private readonly ConcurrentDictionary<string, EdgeRateCounter> _failureCounters = new();
    private readonly ILogger<EdgeRateLimitMiddleware> _logger;
    private readonly Timer _cleanupTimer;

    /// <summary>Creates the middleware.</summary>
    public EdgeRateLimitMiddleware(
        RequestDelegate next,
        string path,
        IOptions<EdgeRateLimitOptions> options,
        ILogger<EdgeRateLimitMiddleware> logger,
        IOptions<EdgeGatewayOptions>? gatewayOptions = null, TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _next = next;
        _path = path.TrimEnd('/');
        _options = options.Value;
        _options.Validate();
        _pseudoPathsEnabled = gatewayOptions?.Value.EnablePseudoPaths ?? false;
        _logger = logger;
        _cleanupTimer = new Timer(CleanupExpired, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <summary>Applies per-scheme rate limits.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method)
            || !EdgePathMatcher.TryMatch(context.Request.Path.Value, _path, _pseudoPathsEnabled, out var pseudoMethod))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (!_options.Enabled)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Peek at the envelope without consuming the body (buffer then rewind).
        EdgeRpcRequest? request = null;
        if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
        {
            context.Request.EnableBuffering();
            try
            {
                request = await System.Text.Json.JsonSerializer.DeserializeAsync<EdgeRpcRequest>(
                    context.Request.Body, EdgeJsonOptions.Default, context.RequestAborted).ConfigureAwait(false);
            }
            catch // pubsoft:exempt PUBSOFT041 "body parse failures are delegated to the gateway middleware"
            {
            }
            context.Request.Body.Position = 0;
        }

        var clientId = request?.ClientId ?? "unknown";
        var scheme = request?.Scheme ?? EdgeAuthScheme.Hmac;
        var remoteIp = context.Connection.RemoteIpAddress;
        var ip = remoteIp == null ? "unknown"
            : remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4().ToString()
            : remoteIp.ToString();

        // ── 1. failure-limit pre-check ──
        var failKey = BuildFailureKey(clientId, scheme, ip);
        if (_options.FailureRateLimitEnabled &&
            _failureCounters.TryGetValue(failKey, out var failCounter) &&
            failCounter.IsExceeded(GetFailureLimit(scheme, _options)))
        {
            _logger.LogWarning("[EdgeRateLimit] failure limit hit key={Key}", failKey);
            await WriteLimitedAsync(context, request, EdgeErrorCodes.FailureRateLimited,
                "Too many failed requests, try again later",
                (int)Math.Max(1, (failCounter.ResetAt - _timeProvider.GetUtcNow().UtcDateTime).TotalSeconds)).ConfigureAwait(false);
            return;
        }

        // ── 2. total-limit pre-check ──
        var totalKey = BuildTotalKey(clientId, scheme, pseudoMethod ?? request?.Method, ip);
        var permitLimit = GetPermitLimit(scheme, _options);
        var window = TimeSpan.FromSeconds(Math.Max(1, _options.WindowSeconds));

        var totalCounter = _totalCounters.GetOrAdd(totalKey,
            _ => new EdgeRateCounter { Count = 0, ResetAt = _timeProvider.GetUtcNow().UtcDateTime.Add(window) });

        if (!await TryAcquireTotalPermitAsync(totalKey, totalCounter, permitLimit, window, context.RequestAborted).ConfigureAwait(false))
        {
            _logger.LogWarning("[EdgeRateLimit] total limit hit key={Key} count={Count} limit={Limit}",
                totalKey, totalCounter.Count, permitLimit);
            await WriteLimitedAsync(context, request, EdgeErrorCodes.RateLimited,
                "Too many requests, try again later",
                (int)Math.Max(1, (totalCounter.ResetAt - _timeProvider.GetUtcNow().UtcDateTime).TotalSeconds)).ConfigureAwait(false);
            return;
        }

        var originalBodyStream = context.Response.Body;
        using var memoryStream = new MemoryStream();
        context.Response.Body = memoryStream;

        try
        {
            await _next(context).ConfigureAwait(false);

            // Failure counting - error codes live in the body (HTTP is always 200).
            if (_options.FailureRateLimitEnabled)
            {
                memoryStream.Position = 0;
                EdgeRpcResponse? rpcResponse = null;
                try
                {
                    rpcResponse = await System.Text.Json.JsonSerializer.DeserializeAsync<EdgeRpcResponse>(
                        memoryStream, EdgeJsonOptions.Default, context.RequestAborted).ConfigureAwait(false);
                }
                catch { /* pubsoft:exempt PUBSOFT041 "non-edge response body — not counted toward failure rate" */ }

                if (rpcResponse is { Ok: false } && !string.Equals(rpcResponse.Code, EdgeErrorCodes.RateLimited, System.StringComparison.Ordinal) && !string.Equals(rpcResponse.Code, EdgeErrorCodes.FailureRateLimited, System.StringComparison.Ordinal))
                {
                    RecordFailure(failKey, TimeSpan.FromSeconds(Math.Max(1, GetFailureWindow(scheme, _options))));
                }
            }
        }
        catch
        {
            if (_options.FailureRateLimitEnabled)
            {
                RecordFailure(failKey, TimeSpan.FromSeconds(Math.Max(1, GetFailureWindow(scheme, _options))));
            }
            throw;
        }
        finally
        {
            memoryStream.Position = 0;
            await memoryStream.CopyToAsync(originalBodyStream, context.RequestAborted).ConfigureAwait(false);
            context.Response.Body = originalBodyStream;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _cleanupTimer.Dispose();


    private async Task<bool> TryAcquireTotalPermitAsync(
        string totalKey,
        EdgeRateCounter counter,
        int permitLimit,
        TimeSpan window,
        CancellationToken cancellationToken)
    {
        EdgeRateQueueWaiter? waiter = null;
        EdgeRateCounter? waiterCounter = null;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReleaseQueuedPermits(counter, permitLimit, window);
                if (waiter?.Completion.Task.IsCompleted == true)
                    return true;

                TimeSpan wait;
                bool detached;
                lock (counter.Gate)
                {
                    detached = !_totalCounters.TryGetValue(totalKey, out var canonical)
                        || !ReferenceEquals(canonical, counter);
                    if (detached)
                    {
                        wait = TimeSpan.Zero;
                    }
                    else
                    {
                        var now = _timeProvider.GetUtcNow().UtcDateTime;
                        if (now >= counter.ResetAt)
                        {
                            counter.Count = 0;
                            counter.ResetAt = now.Add(window);
                        }

                        if (waiter is null && counter.Queue.Count == 0 && counter.Count < permitLimit)
                        {
                            counter.Count++;
                            return true;
                        }

                        if (waiter is null)
                        {
                            if (permitLimit == 0 || _options.QueueLimit == 0 || counter.Queue.Count >= _options.QueueLimit)
                                return false;
                            waiter = new EdgeRateQueueWaiter();
                            waiter.Node = counter.Queue.AddLast(waiter);
                            waiter.Queued = true;
                            waiterCounter = counter;
                        }
                        wait = counter.ResetAt - now;
                    }
                }

                if (detached)
                {
                    if (waiter is not null && waiterCounter is not null)
                    {
                        RemoveQueuedWaiter(waiterCounter, waiter);
                        waiter = null;
                        waiterCounter = null;
                    }
                    counter = _totalCounters.GetOrAdd(totalKey,
                        _ => new EdgeRateCounter { Count = 0, ResetAt = _timeProvider.GetUtcNow().UtcDateTime.Add(window) });
                    continue;
                }

                var delay = Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(1), _timeProvider, cancellationToken);
                var completed = await Task.WhenAny(waiter!.Completion.Task, delay).ConfigureAwait(false);
                if (completed == waiter.Completion.Task)
                    return true;
            }
        }
        finally
        {
            if (waiter is not null && waiterCounter is not null)
                RemoveQueuedWaiter(waiterCounter, waiter);
        }
    }

    private void ReleaseQueuedPermits(EdgeRateCounter counter, int permitLimit, TimeSpan window)
    {
        List<EdgeRateQueueWaiter>? ready = null;
        lock (counter.Gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (now >= counter.ResetAt)
            {
                counter.Count = 0;
                counter.ResetAt = now.Add(window);
            }

            while (counter.Count < permitLimit && counter.Queue.First is not null)
            {
                var queued = counter.Queue.First.Value;
                counter.Queue.RemoveFirst();
                queued.Node = null;
                queued.Queued = false;
                counter.Count++;
                (ready ??= []).Add(queued);
            }
        }

        if (ready is null)
            return;
        foreach (var queued in ready)
            queued.Completion.TrySetResult(null);
    }

    private static void RemoveQueuedWaiter(EdgeRateCounter counter, EdgeRateQueueWaiter waiter)
    {
        lock (counter.Gate)
        {
            if (!waiter.Queued)
                return;
            if (waiter.Node is not null)
                counter.Queue.Remove(waiter.Node);
            waiter.Node = null;
            waiter.Queued = false;
        }
    }

    private static async Task WriteLimitedAsync(HttpContext context, EdgeRpcRequest? request, string code, string message, int retryAfter)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var response = EdgeRpcResponse.Error(code, message);
        if (request is not null)
            response = response.WithDiagnostics(request);
        await System.Text.Json.JsonSerializer.SerializeAsync(context.Response.Body, response, EdgeJsonOptions.Default, context.RequestAborted).ConfigureAwait(false);
    }

    private static string BuildTotalKey(string clientId, EdgeAuthScheme scheme, string? method, string ip)
    {
        // None scheme is rate-limited per IP (no clientId auth).
        if (scheme == EdgeAuthScheme.None)
            return $"total:none:{ip}";

        return $"total:{clientId}:{scheme}:{method ?? "any"}";
    }

    private static string BuildFailureKey(string clientId, EdgeAuthScheme scheme, string ip)
    {
        if (scheme == EdgeAuthScheme.None)
            return $"fail:none:{ip}";

        return $"fail:{clientId}:{scheme}:{ip}";
    }

    private static int GetPermitLimit(EdgeAuthScheme scheme, EdgeRateLimitOptions options) => scheme switch
    {
        EdgeAuthScheme.Hmac => options.HmacPermitLimit,
        EdgeAuthScheme.Session => options.SessionPermitLimit,
        EdgeAuthScheme.Md5 => options.Md5PermitLimit,
        EdgeAuthScheme.None => options.NonePermitLimit,
        _ => options.ClientPermitLimit,
    };

    private static int GetFailureLimit(EdgeAuthScheme scheme, EdgeRateLimitOptions options) => scheme switch
    {
        EdgeAuthScheme.None => options.NoneFailurePermitLimit,
        _ => options.FailurePermitLimit,
    };

    private static int GetFailureWindow(EdgeAuthScheme scheme, EdgeRateLimitOptions options) => scheme switch
    {
        EdgeAuthScheme.None => Math.Max(1, options.FailureWindowSeconds),
        _ => options.FailureWindowSeconds,
    };

    private void RecordFailure(string key, TimeSpan window)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        _failureCounters.AddOrUpdate(
            key,
            _ => new EdgeRateCounter { Count = 1, ResetAt = now.Add(window) },
            (_, existing) =>
            {
                if (now >= existing.ResetAt)
                    return new EdgeRateCounter { Count = 1, ResetAt = now.Add(window) };
                return existing.Increment();
            });

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("[EdgeRateLimit] RecordFailure key={Key} count={Count}", key, _failureCounters[key].Count);
        }
    }

    private void CleanupExpired(object? state)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var kv in _totalCounters.Where(x => x.Value.ResetAt < now).ToList())
        {
            lock (kv.Value.Gate)
            {
                if (kv.Value.QueuedCount == 0 && kv.Value.ResetAt < now)
                    _totalCounters.TryRemove(new KeyValuePair<string, EdgeRateCounter>(kv.Key, kv.Value));
            }
        }

        foreach (var kv in _failureCounters.Where(x => x.Value.ResetAt < now).ToList())
            _failureCounters.TryRemove(kv.Key, out _);
    }
}
