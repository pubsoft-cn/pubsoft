namespace PubSoft.Edge;


/// <summary>
/// Edge gateway options.
/// </summary>
public sealed class EdgeGatewayOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Edge:Gateway";

    /// <summary>
    /// Accepted clock skew for signed requests (seconds). 0 disables the check.
    /// Signature schemes (Hmac/Md5) are rejected when |now - timestamp| exceeds this window.
    /// </summary>
    public int TimestampToleranceSeconds { get; set; } = 300;

    /// <summary>
    /// Accept <c>POST {gatewayPath}/{method}</c> pseudo-paths -- the path tail overrides
    /// <c>envelope.method</c> before dispatch. Off by default (wire-protocol extension);
    /// enable to let OpenAPI/Swagger Try-it-out and Postman call methods directly.
    /// When enabled, <see cref="EdgeRateLimitMiddleware"/> matches pseudo-paths too.
    /// </summary>
    public bool EnablePseudoPaths { get; set; }

    /// <summary>
    /// How requests from clientIds missing from <see cref="IEdgeClientPolicyProvider"/> are treated.
    /// The alpha migration default is <see cref="EdgeUnknownClientBehavior.LegacyOpen"/> so existing
    /// unpinned clients keep their legacy behavior; production registries should finish client
    /// inventory and switch explicitly to <see cref="EdgeUnknownClientBehavior.Reject"/>. MD5 remains
    /// explicit-pin-only in either mode.
    /// </summary>
    public EdgeUnknownClientBehavior UnknownClientBehavior { get; set; } = EdgeUnknownClientBehavior.LegacyOpen;

    /// <summary>
    /// Maximum request envelope size in bytes (default 1 MiB). Oversized envelopes are
    /// rejected with code 10413 before parsing, bounding pre-authentication JSON parse
    /// memory/CPU and body buffering. Size this for the largest legitimate params payload;
    /// must be positive.
    /// </summary>
    public int MaxEnvelopeBytes { get; set; } = 1024 * 1024;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEnvelopeBytes);
        if (!Enum.IsDefined(UnknownClientBehavior))
            throw new ArgumentOutOfRangeException(nameof(UnknownClientBehavior), UnknownClientBehavior, "Unknown client behavior must be a defined value.");
    }
}
