namespace PubSoft.Security;


/// <summary>Outcome of one rate-limit check.</summary>
public sealed class RateLimitResult
{
    /// <summary>Whether the request may proceed.</summary>
    public bool IsAllowed { get; init; }
    /// <summary>Requests that fit immediately under the weighted sliding-window approximation.</summary>
    public int RemainingRequests { get; init; }
    /// <summary>
    /// For allowed requests, end of the current frame. For rejections, the earliest time the next
    /// request fits the decaying weighted quota -- the honest sliding-window retry time, not a frame boundary.
    /// </summary>
    public DateTime ResetTime { get; init; }
    /// <summary>Why the request was rejected, if it was.</summary>
    public string? RejectionReason { get; init; }
}
