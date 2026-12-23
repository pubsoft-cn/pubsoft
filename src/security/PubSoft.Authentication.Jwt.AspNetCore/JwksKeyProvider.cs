using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt.AspNetCore;


/// <summary>Resolves signing keys from a cached JWKS document.</summary>
public sealed class JwksKeyProvider
{
    private const int MaxDocumentBytes = 256 * 1024;
    private const int MaxKeysPerDocument = 64;

    private static readonly Meter MetricsMeter = new("PubSoft.Authentication.Jwt.AspNetCore");
    private static readonly Counter<long> FetchFailures = MetricsMeter.CreateCounter<long>(
        "pubsoft.authentication.jwt.jwks.fetch_failures", "fetches");

    private readonly JwksOptions _options;
    private readonly IMemoryCache _cache;
    private readonly ILogger<JwksKeyProvider> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    /// <summary>Creates the provider.</summary>
    public JwksKeyProvider(IOptions<JwksOptions> options, IMemoryCache cache,
        ILogger<JwksKeyProvider> logger, IHttpClientFactory httpClientFactory)
    {
        _options = options.Value;
        _cache = cache;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>Finds a key by id inside the cached JWKS; null when absent.</summary>
    public Task<SecurityKey?> ResolveSigningKeyAsync(string keyId, CancellationToken ct = default)
        => ResolveSigningKeyAsync(keyId, algorithm: null, ct);

    /// <summary>Finds a key by id and optional exact JOSE algorithm inside the cached JWKS; null when absent.</summary>
    public async Task<SecurityKey?> ResolveSigningKeyAsync(string keyId, string? algorithm, CancellationToken ct = default)
    {
        // Resolved keys share the JWKS set's CacheMinutes lifetime - a per-key
        // cache that outlived the set would keep accepting revoked key IDs.
        var keys = await GetJwksAsync(ct).ConfigureAwait(false);
        if (keys is null) return null;
        foreach (var key in keys)
            if (string.Equals(key.KeyId, keyId, System.StringComparison.Ordinal)
                && AlgorithmMatches(key, algorithm))
                return key;
        return null;
    }

    private static bool AlgorithmMatches(SecurityKey key, string? algorithm)
    {
        if (algorithm is null)
            return true;
        if (string.Equals(algorithm, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal) && key is RsaSecurityKey)
            return true;
        if (key is MlDsaSecurityKey mlDsaKey)
            return string.Equals(JwtAsymmetricAlgorithmPolicy.GetMlDsaAlgorithmName(mlDsaKey.MLDsa.Algorithm), algorithm, StringComparison.Ordinal);
        return key is JsonWebKey jwk
            && string.Equals(JwtAsymmetricAlgorithmPolicy.GetEffectiveAlgorithm(jwk), algorithm, StringComparison.Ordinal);
    }

    private async Task<SecurityKey[]?> GetJwksAsync(CancellationToken ct)
    {
        const string cacheKey = "jwks_keys";
        if (_cache.TryGetValue(cacheKey, out SecurityKey[]? cached) && cached is not null)
            return cached;

        // Single-flight: concurrent resolvers collapse into one outbound fetch instead of
        // stampeding the JWKS endpoint together when the cache expires or the fetch fails.
        await _fetchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(cacheKey, out cached) && cached is not null)
                return cached;

            // The caller's cancellation is honored, but the fetch is additionally bounded
            // by FetchTimeoutSeconds - the resolver bridge passes CancellationToken.None,
            // and a hung endpoint must not pin validation threads for the client default.
            // Hoisted out of the try: catch filters need the scope for attribution, and a
            // using declaration inside the try block is invisible to them.
            using var fetchScope = PubSoft.Resilience.DeadlineScope.Create(
                TimeSpan.FromSeconds(_options.FetchTimeoutSeconds), ct);
            try
            {
                var fetchCt = fetchScope.Token;

                var httpClient = _httpClientFactory.CreateClient(nameof(JwksKeyProvider));
                using var request = new HttpRequestMessage(HttpMethod.Get, JwksUriHelpers.Normalize(_options.JwksUri));
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, fetchCt).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxDocumentBytes)
                    throw new InvalidOperationException($"JWKS responses must be at most {MaxDocumentBytes} bytes.");

                var documentBytes = await ReadBoundedAsync(response.Content, MaxDocumentBytes, fetchCt).ConfigureAwait(false);
                var set = new JsonWebKeySet(Encoding.UTF8.GetString(documentBytes));
                if (set.Keys.Count > MaxKeysPerDocument)
                    throw new InvalidOperationException($"JWKS documents must contain at most {MaxKeysPerDocument} keys.");
                if (set.Keys.GroupBy(key => key.Kid, StringComparer.Ordinal).Any(group => group.Skip(1).Any()))
                    throw new InvalidOperationException("JWKS key ids must be unique.");

                var keys = new List<SecurityKey>();
                foreach (var jwk in set.Keys)
                {
                    var algorithm = JwtAsymmetricAlgorithmPolicy.GetEffectiveAlgorithm(jwk);
                    if (!JwtAsymmetricAlgorithmPolicy.ContainsExact(_options.AllowedAlgorithms, algorithm))
                        continue;
                    if (!JwtAsymmetricAlgorithmPolicy.TryNormalizePublicJwk(jwk, out var normalized))
                        throw new ArgumentException("JWKS contains private, symmetric, or malformed public key material.");
                    JwtSigning.ValidatePublicJwk(normalized);
                    keys.Add(normalized);
                }
                var keyArray = keys.ToArray();
                // Empty sets are cached too - a key-removal response must hold for the
                // TTL, and caching avoids refetching once per token while JWKS is empty.
                _cache.Set(cacheKey, keyArray, TimeSpan.FromMinutes(_options.CacheMinutes));
                return keyArray;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested && !fetchScope.DeadlineFired)
            {
                // Pure caller cancellation says nothing about endpoint health - do not negative-cache
                // it. When the deadline also fired the endpoint genuinely blew its budget, and
                // deadline evidence wins: correlated caller timeouts must not mask a sick JWKS
                // endpoint, so the cancellation falls through to the endpoint-failure path.
                throw;
            }
            catch (Exception ex)
            {
                // Metric twin of the warning log: endpoint-health alerting can key on either
                // signal. Fetch failures and genuine empty key sets intentionally resolve the
                // same way (fail-closed "no keys"), so this counter is the distinguishing signal.
                FetchFailures.Add(1);
                _logger.LogWarning(ex, "JWKS fetch failed from {Uri}", JwksUriHelpers.Redact(_options.JwksUri));
                // Negative caching: failed fetches resolve as "no keys" (fail-closed, identical
                // outcome to before) for a short TTL instead of re-hitting the endpoint once per
                // presented token. A genuine empty JWKS is still cached for the full positive TTL.
                if (_options.FailureCacheSeconds > 0)
                    _cache.Set(cacheKey, Array.Empty<SecurityKey>(), TimeSpan.FromSeconds(_options.FailureCacheSeconds));
                return null;
            }
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[maxBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
        }
        if (total > maxBytes)
            throw new InvalidOperationException($"JWKS responses must be at most {maxBytes} bytes.");
        return buffer[..total];
    }

}
