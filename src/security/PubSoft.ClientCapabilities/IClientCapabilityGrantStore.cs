namespace PubSoft.ClientCapabilities;

/// <summary>
/// Persistence contract for client capability grants. Implementations must validate writes through
/// <see cref="ClientCapabilityGrant.Validate"/> so malformed data never enters through the
/// first-class path, and must invalidate cached reads after mutations (the evaluator caches grant
/// snapshots; a write that does not invalidate delays the security response by the cache TTL).
/// </summary>
public interface IClientCapabilityGrantStore
{
    /// <summary>Reads the grant for <paramref name="clientCode"/>; null when none is registered.</summary>
    Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates or replaces the grant keyed by <see cref="ClientCapabilityGrant.ClientCode"/>.
    /// Replacement is whole-row: partial updates are read-modify-write at the caller, keeping the
    /// concurrency story explicit. Validates before persisting.
    /// </summary>
    Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default);

    /// <summary>Deletes the grant for <paramref name="clientCode"/>; a no-op when absent. After deletion the client denies everything - removal is a security tighten, never a loosening.</summary>
    Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default);
}
