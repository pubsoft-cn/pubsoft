using Microsoft.Extensions.Logging;

namespace PubSoft.Edge;

/// <summary>
/// <see cref="IEdgeSignKeyProvider"/> + client policy provider that periodically pulls
/// this service's edge credential bundle from a registry and merges it over optional
/// local fallback keys (registry wins on conflict).
/// </summary>
/// <remarks>
/// The target-shape bundle is <see cref="RemoteEdgeSignKeyOptions.FetchClientPolicies"/>:
/// registered clients carry an explicit allowed-scheme set and may have no signing secret.
/// The legacy <see cref="RemoteEdgeSignKeyOptions.FetchKeys"/> shape is adapted for migration:
/// a missing/empty legacy pin keeps the historical unpinned non-MD5 behavior, while an
/// unrecognized non-empty pin invalidates the bundle instead of silently widening admission.
/// Refresh semantics: initial fetch starts at construction and repeats every
/// <see cref="RemoteEdgeSignKeyOptions.RefreshInterval"/>; a failed fetch keeps the last good
/// pool. Until the first successful fetch, a key miss triggers a synchronous pull when
/// <see cref="RemoteEdgeSignKeyOptions.RefreshOnMiss"/> is enabled. Unknown clientIds return
/// null - gateway unknown-client behavior decides whether that means legacy-open or reject.
/// </remarks>
public sealed class RemoteEdgeSignKeyProvider : IEdgeSignKeyProvider, IEdgeSchemePolicy, IEdgeClientPolicyProvider, IEdgeSignKeyPoolStatus, IDisposable
{
    private static readonly EdgeAuthScheme[] LegacyUnpinnedSchemes =
        [EdgeAuthScheme.Hmac, EdgeAuthScheme.Session, EdgeAuthScheme.None];
    private static readonly EdgeAuthScheme[] LocalTrustedSchemes = [EdgeAuthScheme.Hmac];

    private readonly RemoteEdgeSignKeyOptions _options;
    private readonly ILogger<RemoteEdgeSignKeyProvider>? _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly Timer _refreshTimer;
    private readonly bool _useClientPolicies;

    private volatile Dictionary<string, EdgeClientPolicy> _clients;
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
        _useClientPolicies = options.FetchClientPolicies is not null;

        _clients = LocalPolicyMap();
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
        var policy = GetClientPolicy(clientId);
        return string.IsNullOrEmpty(policy?.SecretKey) ? null : policy.SecretKey;
    }

    /// <inheritdoc />
    public EdgeClientPolicy? GetClientPolicy(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return null;
        if (!_clients.TryGetValue(clientId, out var policy))
        {
            if (!_remoteLoaded && _options.RefreshOnMiss)
                RefreshAsync(waitForLock: true).GetAwaiter().GetResult(); // pubsoft:exempt PUBSOFT017 "synchronous SPI; first-miss pull is bounded by RefreshOnMissTimeout"
            _clients.TryGetValue(clientId, out policy);
        }
        return policy;
    }

    /// <inheritdoc />
    public EdgeAuthScheme? GetAllowedScheme(string clientId)
    {
        // Legacy single-pin projection: only a singleton modern policy can be represented.
        // Multi-scheme public-client policies intentionally project to null for old readers.
        var policy = GetClientPolicy(clientId);
        return policy is { AllowedSchemes.Count: 1 }
            ? policy.AllowedSchemes.First()
            : null;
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
            Task fetchTask = _useClientPolicies
                ? _options.FetchClientPolicies!(timeoutCts.Token)
                : _options.FetchKeys!(timeoutCts.Token);
            var completed = await Task.WhenAny(fetchTask, Task.Delay(fetchBudget, _timeProvider)).ConfigureAwait(false);
            if (completed != fetchTask)
            {
                // The delegate overran its budget. Fail closed now; the zombie task keeps the
                // lock until it finishes so wedged delegates cannot stack unbounded overlapping
                // fetches, and its late result is discarded in favor of the next scheduled refresh.
                await timeoutCts.CancelAsync().ConfigureAwait(false);
                _lastFetchFailed = true;
                _lastFetchError = $"fetch did not complete within {fetchBudget.TotalSeconds:0.#} seconds";
                _logger?.LogWarning("Edge credential fetch timed out after {Timeout} - keeping the last good pool", fetchBudget);
                _ = ReleaseLockWhenFetchCompletesAsync(fetchTask, timeoutCts); // pubsoft:exempt PUBSOFT062 "continuation only observes the zombie, disposes the cts and releases the lock"
                timeoutCts = null; // ownership moved to the hand-off continuation
                lockHandedOff = true;
                return;
            }

            var merged = LocalPolicyMap();
            if (_useClientPolicies)
            {
                var entries = await ((Task<IReadOnlyList<EdgeClientPolicy>?>)fetchTask).ConfigureAwait(false);
                if (entries is null)
                {
                    _lastFetchFailed = true;
                    _lastFetchError = "fetch returned no client policies";
                    return;
                }

                foreach (var entry in entries)
                {
                    if (entry is null)
                        throw new InvalidDataException("client policy bundle contains a null entry");
                    var normalized = NormalizeClientPolicy(entry);
                    merged[normalized.ClientId] = normalized;
                }
            }
            else
            {
                var entries = await ((Task<IReadOnlyList<EdgeSignKeyEntry>?>)fetchTask).ConfigureAwait(false);
                if (entries is null)
                {
                    _lastFetchFailed = true;
                    _lastFetchError = "fetch returned no entries";
                    return;
                }

                foreach (var entry in entries)
                    if (!string.IsNullOrWhiteSpace(entry.ClientId) && !string.IsNullOrWhiteSpace(entry.SecretKey))
                        merged[entry.ClientId] = LegacyPolicy(entry);
            }

            _clients = merged;
            _remoteLoaded = true;
            _lastFetchFailed = false;
            _lastFetchError = null;
            LastFetchSucceededUtc = _timeProvider.GetUtcNow();
        }
        catch (Exception ex)
        {
            _lastFetchFailed = true;
            _lastFetchError = ex.Message;
            _logger?.LogWarning(ex, "Failed to pull the edge credential bundle - keeping the last good pool");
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

    private Dictionary<string, EdgeClientPolicy> LocalPolicyMap()
    {
        var map = new Dictionary<string, EdgeClientPolicy>(StringComparer.Ordinal);
        var localSchemes = _useClientPolicies ? LocalTrustedSchemes : LegacyUnpinnedSchemes;
        if (_options.LocalKeys is not null)
            foreach (var kv in _options.LocalKeys)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    map[kv.Key] = new EdgeClientPolicy(kv.Key, localSchemes, kv.Value);
        return map;
    }

    private static EdgeClientPolicy LegacyPolicy(EdgeSignKeyEntry entry)
    {
        var pinned = ParseLegacyScheme(entry.Scheme);
        // In the legacy key-table shape every row carried a secret even when its pin did not
        // use signing material. The modern policy axes separate those facts: none/session-only
        // clients intentionally project without a secret instead of falsely looking trusted.
        var usesSignatureMaterial = pinned is null or EdgeAuthScheme.Hmac or EdgeAuthScheme.Md5;
        return new EdgeClientPolicy(
            entry.ClientId,
            pinned.HasValue ? [pinned.Value] : LegacyUnpinnedSchemes,
            usesSignatureMaterial ? entry.SecretKey : null);
    }

    private static EdgeAuthScheme? ParseLegacyScheme(string? scheme)
    {
        if (string.IsNullOrWhiteSpace(scheme))
            return null;
        return scheme.Trim().ToLowerInvariant() switch
        {
            "hmac" => EdgeAuthScheme.Hmac,
            "md5" => EdgeAuthScheme.Md5,
            "session" or "sessionkey" => EdgeAuthScheme.Session,
            "none" => EdgeAuthScheme.None,
            _ => throw new InvalidDataException($"legacy edge scheme pin '{scheme}' is not a known edge auth scheme"),
        };
    }

    private static EdgeClientPolicy NormalizeClientPolicy(EdgeClientPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(policy.ClientId))
            throw new InvalidDataException("client policy bundle contains an entry without a clientId");
        if (policy.AllowedSchemes is null || policy.AllowedSchemes.Count == 0)
            throw new InvalidDataException($"clientId={policy.ClientId} has an empty allowed-scheme set");
        var schemes = policy.AllowedSchemes.Distinct().ToArray();
        if (schemes.Any(scheme => !Enum.IsDefined(scheme)))
            throw new InvalidDataException($"clientId={policy.ClientId} carries an unknown edge auth scheme value");

        var secretKey = policy.SecretKey is { Length: 0 } ? null : policy.SecretKey;
        var usesSignatureScheme = schemes.Any(scheme => scheme is EdgeAuthScheme.Hmac or EdgeAuthScheme.Md5);
        if (usesSignatureScheme && secretKey is null)
            throw new InvalidDataException($"clientId={policy.ClientId} allows a signature scheme without signing material");
        if (!usesSignatureScheme && secretKey is not null)
            throw new InvalidDataException($"clientId={policy.ClientId} carries signing material but does not allow a signature scheme");

        return new EdgeClientPolicy(policy.ClientId, schemes, secretKey, policy.Enabled);
    }
}
