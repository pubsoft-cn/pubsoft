using System.Collections.Concurrent;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>
/// <see cref="IClientAssertionKeyProvider"/> resolving client public keys from a per-client JWKS
/// document (RFC 7517) pulled from the credential registry through a host-injected fetch delegate.
/// RSA/RS256 and AKP ML-DSA keys are supported; every cached key is algorithm-bound.
/// </summary>
/// <remarks>
/// Cache semantics differ from escrowed symmetric-key lanes on purpose: an expired set is never
/// served stale - a rotated-out key must stop verifying, not linger for availability. Cached keys
/// are immutable public-JWK snapshots; verifiers materialize and dispose their own key objects per
/// verification, so no disposable state crosses the boundary. Fetches are single-flight over a fixed
/// stripe of gates; failed or empty results are negatively cached for
/// <see cref="JwksClientAssertionKeyOptions.MissCacheDuration"/> to bound probing cost. The cache
/// is bounded by <see cref="JwksClientAssertionKeyOptions.MaxCacheEntries"/> - probing many unique
/// client ids cannot grow memory without limit. JWKs without a <c>kid</c> are skipped (key ids are
/// required for rotation); a kid-less assertion resolves only when the set holds exactly one key.
/// </remarks>
public sealed class JwksClientAssertionKeyProvider : IClientAssertionKeyProvider, IDisposable
{
    private const int LockStripes = 64;
    private const int MaxClientIdLength = 256;

    private readonly JwksClientAssertionKeyOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim[] _locks =
        Enumerable.Range(0, LockStripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly object _evictionGate = new();

    /// <summary>Creates the provider.</summary>
    public JwksClientAssertionKeyProvider(JwksClientAssertionKeyOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async ValueTask<ClientAssertionPublicKey?> GetPublicKeyAsync(
        string clientId, string? keyId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId)
            || clientId.Length > MaxClientIdLength
            || clientId.Any(char.IsControl))
            return null;

        var entry = await GetEntryAsync(clientId, cancellationToken).ConfigureAwait(false);
        var keys = entry?.Keys;
        if (keys is null || keys.Count == 0)
            return null;
        return keyId is not null
            ? keys.FirstOrDefault(k => string.Equals(k.KeyId, keyId, StringComparison.Ordinal))
            : keys.Count == 1 ? keys[0] : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var gate in _locks)
            gate.Dispose();
        _entries.Clear();
    }

    private async Task<CacheEntry?> GetEntryAsync(string clientId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_entries.TryGetValue(clientId, out var entry) && entry.ExpiresAt > now)
            return entry;

        var gate = _locks[(int)((uint)StringComparer.Ordinal.GetHashCode(clientId) % LockStripes)];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_entries.TryGetValue(clientId, out entry) && entry.ExpiresAt > _timeProvider.GetUtcNow())
                return entry;

            IReadOnlyList<ClientAssertionPublicKey>? keys = null;
            try
            {
                var jwks = await _options.FetchJwks!(clientId, cancellationToken).ConfigureAwait(false);
                keys = Parse(jwks, _options.MaxKeysPerDocument, _options.MaxDocumentBytes);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Caller abort is not endpoint knowledge: caching it as a negative result would
                // let one cancelled request poison the miss cache for every later caller.
                throw;
            }
            catch (Exception) // pubsoft:exempt PUBSOFT041 "fetch/parse failure becomes a negative-cache miss; fail closed by design"
            {
            }

            var next = new CacheEntry(
                _timeProvider.GetUtcNow() + (keys is { Count: > 0 } ? _options.CacheDuration : _options.MissCacheDuration),
                keys);

            // Add + evict under one gate so concurrent refreshes on different stripes
            // cannot overshoot the cap.
            lock (_evictionGate)
            {
                _entries[clientId] = next;
                while (_entries.Count > _options.MaxCacheEntries)
                {
                    var oldest = OldestEvictable(clientId);
                    if (oldest is null || !_entries.TryRemove(oldest, out _))
                        break;
                }
            }
            return next;
        }
        finally
        {
            gate.Release();
        }
    }

    private string? OldestEvictable(string keepClientId)
    {
        string? oldest = null;
        var oldestExpiry = DateTimeOffset.MaxValue;
        foreach (var pair in _entries)
        {
            if (string.Equals(pair.Key, keepClientId, StringComparison.Ordinal)
                || pair.Value.ExpiresAt >= oldestExpiry)
                continue;
            oldestExpiry = pair.Value.ExpiresAt;
            oldest = pair.Key;
        }
        return oldest;
    }

    private static IReadOnlyList<ClientAssertionPublicKey>? Parse(
        string? jwksJson,
        int maxKeysPerDocument,
        int maxDocumentBytes)
    {
        if (string.IsNullOrWhiteSpace(jwksJson))
            return null;
        if (Encoding.UTF8.GetByteCount(jwksJson) > maxDocumentBytes)
            return null;

        JsonWebKeySet set;
        try
        {
            set = new JsonWebKeySet(jwksJson);
        }
        catch (Exception)
        {
            return null;
        }

        // The byte cap above bounds JSON parsing; this count cap avoids key-validation
        // work and cache occupancy for documents with too many JWKs.
        if (set.Keys.Count > maxKeysPerDocument)
            return null;

        var keys = new List<ClientAssertionPublicKey>(Math.Min(set.Keys.Count, maxKeysPerDocument));
        foreach (var jwk in set.Keys)
        {
            try
            {
                keys.Add(new ClientAssertionPublicKey(jwk));
            }
            catch (Exception) // pubsoft:exempt PUBSOFT041 "malformed or unsupported JWK is skipped; an empty yield becomes a miss entry"
            {
            }
        }
        return keys.Count > 0 ? keys : null;
    }

    private sealed record CacheEntry(DateTimeOffset ExpiresAt, IReadOnlyList<ClientAssertionPublicKey>? Keys);
}
