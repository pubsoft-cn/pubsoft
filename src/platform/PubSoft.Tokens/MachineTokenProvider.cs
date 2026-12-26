using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using PubSoft.Authentication.Jwt;

namespace PubSoft.Tokens;


/// <summary>Issues machine JWTs locally with per-credential-key claims and caching.</summary>
public sealed class MachineTokenProvider : ITokenProvider, IDisposable
{
    /// <summary>Keyed-DI service key for resolving this provider when multiple <see cref="ITokenProvider"/> implementations coexist.</summary>
    public const string ServiceKey = "machine";

    private const int MaxCachedTokens = 1024;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    private readonly MachineTokenOptions _options;
    private readonly SymmetricSigningKeyMaterial _keyMaterial;
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> _cache = new(StringComparer.Ordinal);
    private readonly object _cacheWriteGate = new();

    /// <summary>Creates the provider.</summary>
    public MachineTokenProvider(IOptions<MachineTokenOptions> options)
    {
        _options = options.Value;
        _keyMaterial = JwtSigning.ImportSymmetricKey(_options.KeyId, JwtSigning.ResolveSymmetricKeyBytes(_options.SigningKey));
    }

    /// <inheritdoc />
    public Task<string?> GetTokenAsync(string credentialKey, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        if (_cache.TryGetValue(credentialKey, out var cached) && cached.ExpiresAt - _options.RefreshBefore > now)
            return Task.FromResult<string?>(cached.Token);

        var isConfigured = _options.Credentials.TryGetValue(credentialKey, out var credential);
        if (!isConfigured && !_options.AllowUnconfiguredCredentials)
        {
            // Fail closed: signing a valid token with empty claims for an unknown key silently
            // manufactures credentials the host never configured. Cache nothing either - the
            // unknown-key call would otherwise pin an entry per distinct key forever.
            return Task.FromResult<string?>(null);
        }
        var claims = isConfigured
            ? credential!.Claims
            : new Dictionary<string, string>(StringComparer.Ordinal);
        using var overrideKeyMaterial = credential?.SigningKey is { } key
            ? JwtSigning.ImportSymmetricKey(credential.KeyId ?? _options.KeyId, JwtSigning.ResolveSymmetricKeyBytes(key))
            : null;
        var keyMaterial = overrideKeyMaterial ?? _keyMaterial;
        var token = JwtSigning.CreateAccessToken(keyMaterial, _options.Issuer, _options.Audience, claims, _options.Lifetime);
        CacheToken(credentialKey, token, now.Add(_options.Lifetime), now);
        return Task.FromResult<string?>(token);
    }

    /// <inheritdoc />
    public Task InvalidateAsync(string credentialKey, CancellationToken cancellationToken = default)
    {
        _cache.TryRemove(credentialKey, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _keyMaterial.Dispose();

    // Writes are serialized so the cache is a hard bound rather than a statistically bounded
    // concurrent dictionary. Caching is an optimization: a full table skips the write but never
    // suppresses token issuance for a configured/allowed key.
    private void CacheToken(string credentialKey, string token, DateTimeOffset expiresAt, DateTimeOffset utcNow)
    {
        lock (_cacheWriteGate)
        {
            foreach (var pair in _cache)
            {
                if (pair.Value.ExpiresAt <= utcNow)
                    _cache.TryRemove(pair.Key, out _);
            }

            if (!_cache.TryGetValue(credentialKey, out _) && _cache.Count >= MaxCachedTokens)
                return;
            _cache[credentialKey] = (token, expiresAt);
        }
    }
}
