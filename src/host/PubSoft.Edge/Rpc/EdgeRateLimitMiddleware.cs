using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PubSoft.Edge;


/// <summary>
/// Edge rate-limit middleware -- install before <see cref="EdgeGatewayMiddleware"/>.
///
/// Layers:
/// - unconditional per-IP aggregate ceilings: bound the product of any clientId/method
///   rotation, because envelope fields are unauthenticated input
/// - per-partition total limit (clientId + scheme + method), returns a rate-limit response when exceeded
/// - per-partition + per-IP failure limit: counts only auth failures/handler errors, blocks probing
///
/// Client-id cardinality is bounded per IP; over-cap identities fall back to shared IP+scheme
/// buckets, and counter dictionaries are capacity-bounded with a shared overflow bucket.
///
/// The path is supplied to the middleware and must match UseEdgeGateway.
/// </summary>
public sealed class EdgeRateLimitMiddleware : IDisposable
{
    private const int MaxKeyComponentLength = 128;
    private const string TotalOverflowKey = "total:overflow";
    private const string FailureOverflowKey = "fail:overflow";

    private readonly RequestDelegate _next;
    private readonly TimeProvider _timeProvider;
    private readonly string _path;
    private readonly EdgeRateLimitOptions _options;
    private readonly bool _pseudoPathsEnabled;
    private readonly int _maxEnvelopeBytes;
    private readonly EdgeClientIdCardinalityGuard _cardinalityGuard;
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
        _maxEnvelopeBytes = gatewayOptions?.Value.MaxEnvelopeBytes ?? new EdgeGatewayOptions().MaxEnvelopeBytes;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_maxEnvelopeBytes);
        _cardinalityGuard = new EdgeClientIdCardinalityGuard(
            _options.MaxClientIdsPerIp, _options.MaxTrackedIps,
            TimeSpan.FromSeconds(_options.ClientIdWindowSeconds), _timeProvider);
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

        // Peek at the envelope without consuming the body (bounded read, then rewind).
        // Oversized or unparseable bodies stay unparsed here - the gateway enforces the
        // size cap and reports the protocol error; they are keyed as "unknown" below.
        EdgeRpcRequest? request = null;
        var declaredLength = context.Request.ContentLength;
        var hasBody = declaredLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding");
        var withinCap = declaredLength is null || declaredLength <= _maxEnvelopeBytes;
        if (hasBody && withinCap)
        {
            context.Request.EnableBuffering();
            try
            {
                var bytes = await EdgeEnvelopeReader.ReadBoundedAsync(
                    context.Request.Body, _maxEnvelopeBytes, context.RequestAborted).ConfigureAwait(false);
                if (bytes is not null)
                {
                    request = System.Text.Json.JsonSerializer.Deserialize<EdgeRpcRequest>(bytes, EdgeJsonOptions.Default);
                    if (request is not null)
                        context.Items[EdgeEnvelopeReader.ParsedRequestItemKey] = request;
                }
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

        // Partition identity resolution: unauthenticated clientId/method rotation must not
        // mint fresh partitions. Over-length or over-cap clientIds fall back to shared
        // IP+scheme buckets; over-length methods collapse into the method-less bucket.
        var useClientKey = scheme != EdgeAuthScheme.None
            && clientId.Length <= MaxKeyComponentLength
            && _cardinalityGuard.Admit(ip, clientId);
        var methodRaw = pseudoMethod ?? request?.Method;
        var methodKey = methodRaw is { Length: > MaxKeyComponentLength } ? null : methodRaw;

        var failKey = BuildFailureKey(clientId, scheme, ip, useClientKey);
        var failWindow = TimeSpan.FromSeconds(Math.Max(1, GetFailureWindow(scheme, _options)));

        // ── 1. failure-limit pre-check: unconditional per-IP aggregate first, then partition ──
        var aggregateFailKey = BuildAggregateFailureKey(ip);
        if (_options.FailureRateLimitEnabled)
        {
            if (_options.PerIpFailurePermitLimit > 0
                && _failureCounters.TryGetValue(aggregateFailKey, out var aggregateFailCounter)
                && aggregateFailCounter.IsExceeded(_options.PerIpFailurePermitLimit))
            {
                _logger.LogWarning("[EdgeRateLimit] aggregate per-IP failure limit hit ip={Ip}", ip);
                await WriteLimitedAsync(context, request, EdgeErrorCodes.FailureRateLimited,
                    "Too many failed requests, try again later",
                    (int)Math.Max(1, (aggregateFailCounter.ResetAt - _timeProvider.GetUtcNow().UtcDateTime).TotalSeconds)).ConfigureAwait(false);
                return;
            }

            if (_failureCounters.TryGetValue(failKey, out var failCounter) &&
                failCounter.IsExceeded(GetFailureLimit(scheme, _options)))
            {
                _logger.LogWarning("[EdgeRateLimit] failure limit hit key={Key}", failKey);
                await WriteLimitedAsync(context, request, EdgeErrorCodes.FailureRateLimited,
                    "Too many failed requests, try again later",
                    (int)Math.Max(1, (failCounter.ResetAt - _timeProvider.GetUtcNow().UtcDateTime).TotalSeconds)).ConfigureAwait(false);
                return;
            }
        }

        // ── 2. unconditional per-IP aggregate total ceiling (no queueing) ──
        var window = TimeSpan.FromSeconds(Math.Max(1, _options.WindowSeconds));
        if (_options.PerIpPermitLimit > 0)
        {
            var (_, aggregateCounter) = AcquireTotalCounter(BuildAggregateTotalKey(ip), window);
            if (!TryConsumeFixed(aggregateCounter, _options.PerIpPermitLimit, window))
            {
                _logger.LogWarning("[EdgeRateLimit] aggregate per-IP total limit hit ip={Ip} count={Count} limit={Limit}",
                    ip, aggregateCounter.Count, _options.PerIpPermitLimit);
                await WriteLimitedAsync(context, request, EdgeErrorCodes.RateLimited,
                    "Too many requests, try again later",
                    (int)Math.Max(1, (aggregateCounter.ResetAt - _timeProvider.GetUtcNow().UtcDateTime).TotalSeconds)).ConfigureAwait(false);
                return;
            }
        }

        // ── 3. partition total limit ──
        var permitLimit = GetPermitLimit(scheme, _options);
        var (totalKey, totalCounter) = AcquireTotalCounter(BuildTotalKey(clientId, scheme, methodKey, ip, useClientKey), window);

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
                    RecordFailures(failKey, aggregateFailKey, failWindow);
                }
            }
        }
        catch
        {
            if (_options.FailureRateLimitEnabled)
            {
                RecordFailures(failKey, aggregateFailKey, failWindow);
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
                    (totalKey, counter) = AcquireTotalCounter(totalKey, window);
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

    private static string BuildTotalKey(string clientId, EdgeAuthScheme scheme, string? method, string ip, bool useClientKey)
    {
        // None scheme is rate-limited per IP (no clientId auth).
        if (scheme == EdgeAuthScheme.None)
            return $"total:none:{ip}";

        // Over-cap or abusive clientIds collapse into a shared per-IP+scheme bucket so
        // rotating forged identities cannot multiply the total quota.
        if (!useClientKey)
            return $"total:ipf:{scheme}:{ip}";

        return $"total:{clientId}:{scheme}:{method ?? "any"}";
    }

    private static string BuildFailureKey(string clientId, EdgeAuthScheme scheme, string ip, bool useClientKey)
    {
        if (scheme == EdgeAuthScheme.None)
            return $"fail:none:{ip}";

        if (!useClientKey)
            return $"fail:ipf:{scheme}:{ip}";

        return $"fail:{clientId}:{scheme}:{ip}";
    }

    private static string BuildAggregateTotalKey(string ip) => $"total:ipagg:{ip}";

    private static string BuildAggregateFailureKey(string ip) => $"fail:ipagg:{ip}";

    private EdgeRateCounter NewCounter(TimeSpan window)
        => new() { Count = 0, ResetAt = _timeProvider.GetUtcNow().UtcDateTime.Add(window) };

    /// <summary>
    /// Resolves the counter for a partition key. At dictionary capacity, unseen keys share the
    /// overflow bucket instead of growing memory without bound; already-tracked partitions are
    /// unaffected. The returned key is the effective dictionary key (possibly the overflow key).
    /// </summary>
    private (string Key, EdgeRateCounter Counter) AcquireTotalCounter(string key, TimeSpan window)
    {
        if (_totalCounters.TryGetValue(key, out var existing))
            return (key, existing);
        if (_totalCounters.Count < _options.MaxPartitions)
            return (key, _totalCounters.GetOrAdd(key, _ => NewCounter(window)));
        return (TotalOverflowKey, _totalCounters.GetOrAdd(TotalOverflowKey, _ => NewCounter(window)));
    }

    /// <summary>Non-queuing fixed-window consume used by the unconditional aggregate ceilings.</summary>
    private bool TryConsumeFixed(EdgeRateCounter counter, int permitLimit, TimeSpan window)
    {
        lock (counter.Gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (now >= counter.ResetAt)
            {
                counter.Count = 0;
                counter.ResetAt = now.Add(window);
            }
            if (counter.Count >= permitLimit)
                return false;
            counter.Count++;
            return true;
        }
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

    /// <summary>Records a failure into both the partition bucket and the unconditional per-IP
    /// aggregate bucket. At dictionary capacity unseen keys share the overflow bucket.</summary>
    private void RecordFailures(string partitionKey, string aggregateKey, TimeSpan window)
    {
        RecordFailure(partitionKey, window);
        if (_options.PerIpFailurePermitLimit > 0)
            RecordFailure(aggregateKey, window);
    }

    private void RecordFailure(string key, TimeSpan window)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (!_failureCounters.ContainsKey(key) && _failureCounters.Count >= _options.MaxPartitions)
            key = FailureOverflowKey;
        var updated = _failureCounters.AddOrUpdate(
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
            _logger.LogDebug("[EdgeRateLimit] RecordFailure key={Key} count={Count}", key, updated.Count);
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
