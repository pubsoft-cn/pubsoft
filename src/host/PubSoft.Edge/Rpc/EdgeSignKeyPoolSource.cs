namespace PubSoft.Edge;

/// <summary>Which key material the remote edge sign-key pool is currently serving.</summary>
public enum EdgeSignKeyPoolSource
{
    /// <summary>Startup state before the first remote fetch outcome is known; serving the configured local fallback keys.</summary>
    LocalFallback,

    /// <summary>Remote bundle loaded and the last fetch succeeded.</summary>
    Remote,

    /// <summary>The last fetch failed, timed out, or returned nothing - serving the local fallback keys or the
    /// last known good pool while key rotations are not propagating. Reported regardless of whether a remote
    /// bundle was ever loaded, so an initial registry outage is visible to readiness checks.</summary>
    Degraded
}
