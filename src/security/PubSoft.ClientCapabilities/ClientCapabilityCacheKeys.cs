namespace PubSoft.ClientCapabilities;

/// <summary>The shared cache key format both the evaluator and write-path invalidation use.</summary>
public static class ClientCapabilityCacheKeys
{
    /// <summary>Builds the cache key for one client code under a configured prefix.</summary>
    public static string For(string cacheKeyPrefix, string clientCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKeyPrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientCode);
        return string.Concat(cacheKeyPrefix, clientCode);
    }
}
