using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt.AspNetCore;


/// <summary>Resolves signing keys from a cached JWKS document.</summary>
public sealed class JwksKeyProvider
{
    private readonly JwksOptions _options;
    private readonly IMemoryCache _cache;
    private readonly ILogger<JwksKeyProvider> _logger;
    private readonly IHttpClientFactory _httpClientFactory;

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
        try
        {
            var httpClient = _httpClientFactory.CreateClient(nameof(JwksKeyProvider));
            var set = await httpClient.GetFromJsonAsync<JsonWebKeySet>(NormalizeUri(_options.JwksUri), ct).ConfigureAwait(false);
            var keys = new List<SecurityKey>();
            foreach (var jwk in set?.Keys ?? Enumerable.Empty<JsonWebKey>())
            {
                var algorithm = JwtAsymmetricAlgorithmPolicy.GetEffectiveAlgorithm(jwk);
                if (!JwtAsymmetricAlgorithmPolicy.ContainsExact(_options.AllowedAlgorithms, algorithm))
                    continue;
                if (!JwtAsymmetricAlgorithmPolicy.TryNormalizePublicJwk(jwk, out var normalized))
                    throw new ArgumentException("JWKS contains private or malformed public key material.");
                JwtSigning.ValidatePublicJwk(normalized);
                keys.Add(normalized);
            }
            var keyArray = keys.ToArray();
            // Empty sets are cached too - a key-removal response must hold for the
            // TTL, and caching avoids refetching once per token while JWKS is empty.
            _cache.Set(cacheKey, keyArray, TimeSpan.FromMinutes(_options.CacheMinutes));
            return keyArray;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "JWKS fetch failed from {Uri}", _options.JwksUri);
            return null;
        }
    }

    private static string NormalizeUri(string uri)
        => uri.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? uri : $"{uri.TrimEnd('/')}/.well-known/jwks.json";
}
