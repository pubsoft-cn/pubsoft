namespace PubSoft.Edge;

/// <summary>How the gateway treats a clientId missing from the client-policy registry.</summary>
public enum EdgeUnknownClientBehavior
{
    /// <summary>
    /// Migration-compatible behavior: unknown clients remain unpinned for non-MD5 schemes
    /// (MD5 still requires explicit registration). Intended as a time-boxed rollout mode.
    /// </summary>
    LegacyOpen = 0,

    /// <summary>Target posture: unregistered clientIds are rejected before dispatch.</summary>
    Reject = 1,
}
