using Microsoft.Extensions.Logging;

namespace PubSoft.Edge;

/// <summary>
/// <see cref="IEdgeSignKeyProvider"/> + <see cref="IEdgeSchemePolicy"/> that periodically pulls
/// this service's edge sign-key bundle from a credential registry and merges it over optional
/// local fallback keys (registry wins on conflict).
/// </summary>
/// <remarks>
/// Refresh semantics: initial fetch starts at construction and repeats every
/// <see cref="RemoteEdgeSignKeyOptions.RefreshInterval"/>; a failed fetch keeps the last good
/// pool. Until the first successful fetch, a key miss triggers a synchronous pull when
/// <see cref="RemoteEdgeSignKeyOptions.RefreshOnMiss"/> is enabled. Unknown clientIds return
/// null - the gateway then fails closed.
/// </remarks>
public sealed class RemoteEdgeSignKeyProvider : IEdgeSignKeyProvider, IEdgeSchemePolicy, IEdgeSignKeyPoolStatus, IDisposable
{
    private readonly RemoteEdgeSignKeyOptions _options;
    private readonly ILogger<RemoteEdgeSignKeyProvider>? _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly Timer _refreshTimer;

    private volatile Dictionary<string, (string Key, string? Scheme)> _keys;
    private volatile bool _remoteLoaded;
    private volatile bool _lastFetchFailed;
    private volatile string? _lastFetchError;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the provider, seeds local fallback keys, and starts the refresh loop.</summary>
    public RemoteEdgeSignKeyProvider(RemoteEdgeSignKeyOptions options, ILogger<RemoteEdgeSignKeyProvider>? logger = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _keys = LocalKeyMap();
        _ = RefreshAsync(); // pubsoft:exempt PUBSOFT062 "RefreshAsync catches all fetch failures into degraded-state fields"
        _refreshTimer = new Timer(_ => _ = RefreshAsync(), null, _options.RefreshInterval, _options.RefreshInterval); // pubsoft:exempt PUBSOFT062 "RefreshAsync catches all fetch failures into degraded-state fields"
    }

    /// <inheritdoc />
    public EdgeSignKeyPoolSource Source =>
        _lastFetchFailed ? EdgeSignKeyPoolSource.Degraded
        : !_remoteLoaded ? EdgeSignKeyPoolSource.LocalFallback
        : EdgeSignKeyPoolSource.Remote;

    /// <inheritdoc />
    public DateTimeOffset? LastFetchSucceededUtc { get; private set; }

    /// <inheritdoc />
    public string? LastFetchError => _lastFetchError;

    /// <inheritdoc />
    public bool ShowSignDebug => false;

    /// <inheritdoc />
    public string? GetSecretKey(string clientId)
    {
        if (!_keys.TryGetValue(clientId, out var entry))
        {
            if (!_remoteLoaded && _options.RefreshOnMiss)
                RefreshAsync(waitForLock: true).GetAwaiter().GetResult(); // pubsoft:exempt PUBSOFT017 "synchronous SPI; first-miss pull is bounded by RefreshOnMissTimeout"
            _keys.TryGetValue(clientId, out entry);
        }
        return entry.Key;
    }

    /// <inheritdoc />
    public EdgeAuthScheme? GetAllowedScheme(string clientId)
    {
        if (!_keys.TryGetValue(clientId, out var entry) || entry.Scheme is null)
            return null;
        return entry.Scheme.Trim().ToLowerInvariant() switch
        {
            "hmac" => EdgeAuthScheme.Hmac,
            "md5" => EdgeAuthScheme.Md5,
            "session" or "sessionkey" => EdgeAuthScheme.Session,
            "none" => EdgeAuthScheme.None,
            _ => null,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _refreshTimer.Dispose();
        _refreshLock.Dispose();
    }

    private async Task RefreshAsync(bool waitForLock = false)
    {
        // The synchronous first-miss pull waits for an in-flight refresh (bounded); the
        // background timer skips instead of stacking behind a slow fetch. The lock wait and
        // the fetch itself share the RefreshOnMissTimeout budget, so a slow or hung registry
        // delegate cannot block the synchronous lookup beyond the documented upper bound or
        // wedge key rotation by holding the refresh lock forever.
        var timeout = _options.RefreshOnMissTimeout;
        var startedAt = _timeProvider.GetUtcNow();
        var acquired = waitForLock
            ? await _refreshLock.WaitAsync(timeout).ConfigureAwait(false)
            : await _refreshLock.WaitAsync(0).ConfigureAwait(false);
        if (!acquired)
            return;

        var lockHandedOff = false;
        CancellationTokenSource? timeoutCts = null;
        try
        {
            var fetchBudget = waitForLock ? timeout - (_timeProvider.GetUtcNow() - startedAt) : timeout;
            if (fetchBudget <= TimeSpan.Zero)
                return;

            timeoutCts = new CancellationTokenSource(fetchBudget, _timeProvider);
            var fetchTask = _options.FetchKeys!(timeoutCts.Token);
            var completed = await Task.WhenAny(fetchTask, Task.Delay(fetchBudget, _timeProvider)).ConfigureAwait(false);
            if (completed != fetchTask)
            {
                // The delegate overran its budget. Fail closed now; the zombie task keeps the
                // lock until it finishes so wedged delegates cannot stack unbounded overlapping
                // fetches, and its late result is discarded in favor of the next scheduled refresh.
                await timeoutCts.CancelAsync().ConfigureAwait(false);
                _lastFetchFailed = true;
                _lastFetchError = $"fetch did not complete within {fetchBudget.TotalSeconds:0.#} seconds";
                _logger?.LogWarning("Edge sign-key fetch timed out after {Timeout} - keeping the last good pool", fetchBudget);
                _ = ReleaseLockWhenFetchCompletesAsync(fetchTask, timeoutCts); // pubsoft:exempt PUBSOFT062 "continuation only observes the zombie, disposes the cts and releases the lock"
                timeoutCts = null; // ownership moved to the hand-off continuation
                lockHandedOff = true;
                return;
            }

            var entries = await fetchTask.ConfigureAwait(false);
            if (entries is null)
            {
                _lastFetchFailed = true;
                _lastFetchError = "fetch returned no entries";
                return;
            }

            var merged = LocalKeyMap();
            foreach (var entry in entries)
                if (!string.IsNullOrWhiteSpace(entry.ClientId) && !string.IsNullOrWhiteSpace(entry.SecretKey))
                    merged[entry.ClientId] = (entry.SecretKey, entry.Scheme);

            _keys = merged;
            _remoteLoaded = true;
            _lastFetchFailed = false;
            _lastFetchError = null;
            LastFetchSucceededUtc = _timeProvider.GetUtcNow();
        }
        catch (Exception ex)
        {
            _lastFetchFailed = true;
            _lastFetchError = ex.Message;
            _logger?.LogWarning(ex, "Failed to pull the edge sign-key bundle - keeping the last good pool");
        }
        finally
        {
            timeoutCts?.Dispose();
            if (!lockHandedOff)
                _refreshLock.Release();
        }
    }

    private async Task ReleaseLockWhenFetchCompletesAsync(Task fetchTask, CancellationTokenSource timeoutCts)
    {
        try
        {
            await fetchTask.ConfigureAwait(false);
        }
        catch // pubsoft:exempt PUBSOFT041 "observed so the abandoned task cannot surface as UnobservedTaskException; the timeout failure was already recorded when the fetch overran its budget"
        {
        }
        finally
        {
            timeoutCts.Dispose();
            try
            {
                _refreshLock.Release();
            }
            catch (ObjectDisposedException) // pubsoft:exempt PUBSOFT041 "provider disposed while the abandoned fetch was still in flight"
            {
            }
        }
    }

    private Dictionary<string, (string Key, string? Scheme)> LocalKeyMap()
    {
        var map = new Dictionary<string, (string Key, string? Scheme)>(StringComparer.Ordinal);
        if (_options.LocalKeys is not null)
            foreach (var kv in _options.LocalKeys)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    map[kv.Key] = (kv.Value, null);
        return map;
    }

}
