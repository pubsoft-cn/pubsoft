using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Caching;

namespace PubSoft.ClientCapabilities;

/// <summary>
/// Cache-wrapping evaluator: grant snapshots (including negative results) are cached for
/// <see cref="ClientCapabilityOptions.CacheLifetime"/> so enforcement never hits the store per
/// request, while matrix changes still propagate within minutes. The cache is an optimization,
/// never part of the trust chain: when it fails, evaluation falls through to the store and the
/// security posture is unchanged - only latency degrades.
/// </summary>
public sealed class ClientCapabilityEvaluator : IClientCapabilityEvaluator
{
    private readonly IClientCapabilityGrantStore _store;
    private readonly ICache _cache;
    private readonly ClientCapabilityOptions _options;
    private readonly ILogger<ClientCapabilityEvaluator>? _logger;

    /// <summary>Creates the evaluator.</summary>
    public ClientCapabilityEvaluator(
        IClientCapabilityGrantStore store,
        ICache cache,
        IOptions<ClientCapabilityOptions> options,
        ILogger<ClientCapabilityEvaluator>? logger = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ClientCapabilityDecision> CheckAsync(
        string clientCode,
        string action,
        IReadOnlyDictionary<string, string?>? dimensionValues = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var grant = await GetGrantAsync(clientCode, cancellationToken).ConfigureAwait(false);
        return ClientCapabilityEvaluation.Evaluate(grant, clientCode, action, dimensionValues);
    }

    private async Task<ClientCapabilityGrant?> GetGrantAsync(string clientCode, CancellationToken cancellationToken)
    {
        var key = ClientCapabilityCacheKeys.For(_options.CacheKeyPrefix, clientCode);
        try
        {
            var entry = await _cache.GetOrSetAsync(
                key,
                async () =>
                {
                    var grant = await _store.GetAsync(clientCode, cancellationToken).ConfigureAwait(false);
                    return new ClientCapabilityCacheEntry(grant, grant is null);
                },
                _options.CacheLifetime,
                cancellationToken).ConfigureAwait(false);
            return entry.IsMissing ? null : entry.Grant;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The cache is an optimization, never part of the trust chain: a cache outage falls
            // through to the store at unchanged security posture. Only latency degrades.
            _logger?.LogWarning(exception, "Client capability cache failed for key '{Key}'; evaluating against the store directly.", key);
            return await _store.GetAsync(clientCode, cancellationToken).ConfigureAwait(false);
        }
    }

    // Cached shape. Missing rows are cached too (the negative result), or an unregistered
    // caller - exactly the population a gate keeps out - would hit the store on every attempt.
    private sealed class ClientCapabilityCacheEntry(ClientCapabilityGrant? grant, bool isMissing)
    {
        public ClientCapabilityGrant? Grant { get; } = grant;
        public bool IsMissing { get; } = isMissing;
    }
}
