using System.Collections.Concurrent;

namespace PubSoft.Authentication.OAuthProviders;

/// <summary>
/// Process-wide OAuth access-token cache with a hard distinct-key bound. Writes are serialized so
/// concurrent token refreshes cannot overrun capacity; when every slot is still valid, caching is
/// skipped because it is an optimization rather than a correctness requirement.
/// </summary>
internal sealed class BoundedAccessTokenCache
{
    private readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresAt)> _entries = new(StringComparer.Ordinal);
    private readonly object _writeGate = new();
    private readonly int _maxEntries;

    public BoundedAccessTokenCache(int maxEntries)
    {
        if (maxEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _maxEntries = maxEntries;
    }

    internal int Count => _entries.Count;

    public bool TryGet(string key, DateTime usableUntil, out string token)
    {
        if (_entries.TryGetValue(key, out var entry) && entry.ExpiresAt > usableUntil)
        {
            token = entry.Token;
            return true;
        }

        token = string.Empty;
        return false;
    }

    public void Set(string key, string token, DateTime expiresAt, DateTime utcNow)
    {
        lock (_writeGate)
        {
            foreach (var pair in _entries)
            {
                if (pair.Value.ExpiresAt <= utcNow)
                    _entries.TryRemove(pair.Key, out _);
            }

            if (!_entries.TryGetValue(key, out _) && _entries.Count >= _maxEntries)
                return;
            _entries[key] = (token, expiresAt);
        }
    }
}
