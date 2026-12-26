namespace PubSoft.ClientCapabilities;

/// <summary>Evaluator cache discipline options.</summary>
public sealed class ClientCapabilityOptions
{
    /// <summary>
    /// Cache entry lifetime, default 60 seconds. Matrix changes propagate within minutes by design:
    /// long caching dulls the security response, so a disabled or deleted grant must take effect
    /// quickly. Do not raise this without an explicit operational reason.
    /// </summary>
    public TimeSpan CacheLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Cache key prefix. Store implementations that invalidate on write share this prefix through
    /// <see cref="ClientCapabilityCacheKeys.For"/> - change it in one place (the options consumed by
    /// both) or invalidation misses.
    /// </summary>
    public string CacheKeyPrefix { get; set; } = "pubsoft:client-capabilities:";
}
