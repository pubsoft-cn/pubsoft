namespace PubSoft.Edge;

/// <summary>
/// Edge gateway sub-codes -- the stable, machine-readable detail vocabulary carried in
/// <see cref="EdgeRpcResponse.SubCode"/> alongside the coarse category <see cref="EdgeRpcResponse.Code"/>.
///
/// Clients branch programmatically on these values; the coarse code alone cannot distinguish
/// e.g. an expired session (re-login and retry) from a replayed nonce (a security signal).
/// Naming follows the open-platform convention: lowercase dotted words, the <c>edge.*</c>
/// namespace reserved for gateway-defined errors. Business handlers define their own sub-code
/// vocabulary in a handler-owned namespace (conventionally the business domain, e.g. <c>inventory.*</c>)
/// and should treat it as published API contract -- stable, enumerated, documented.
///
/// New gateway error kinds must extend this vocabulary rather than reuse a sibling value.
/// </summary>
public static class EdgeSubCodes
{
    // ── envelope / request format (coarse code 10400/10413) ──
    /// <summary>Request JSON failed to parse.</summary>
    public const string MalformedEnvelope = "edge.malformed-envelope";
    /// <summary>method is empty.</summary>
    public const string MissingMethod = "edge.missing-method";
    /// <summary>clientId is empty.</summary>
    public const string MissingClientId = "edge.missing-client-id";
    /// <summary>params failed to deserialize into the handler's parameter type.</summary>
    public const string InvalidParams = "edge.invalid-params";
    /// <summary>Handler-level argument validation failed.</summary>
    public const string InvalidArgument = "edge.invalid-argument";
    /// <summary>timestamp outside the accepted tolerance window.</summary>
    public const string InvalidTimestamp = "edge.invalid-timestamp";
    /// <summary>Request envelope exceeds the configured maximum size.</summary>
    public const string PayloadTooLarge = "edge.payload-too-large";

    // ── authentication (coarse code 10401) ──
    /// <summary>Handler or client policy does not accept this scheme.</summary>
    public const string SchemeNotAccepted = "edge.scheme-not-accepted";
    /// <summary>Unknown scheme.</summary>
    public const string UnknownScheme = "edge.unknown-scheme";
    /// <summary>No signing key configured for the clientId.</summary>
    public const string ClientNotConfigured = "edge.client-not-configured";
    /// <summary>Signature verification failed.</summary>
    public const string InvalidSignature = "edge.invalid-signature";
    /// <summary>nonce is required for signature schemes.</summary>
    public const string MissingNonce = "edge.missing-nonce";
    /// <summary>The nonce was already consumed - replay of a signed request.</summary>
    public const string NonceReused = "edge.nonce-reused";
    /// <summary>sessionKey credential is empty.</summary>
    public const string MissingSessionKey = "edge.missing-session-key";
    /// <summary>sessionKey expired or does not exist.</summary>
    public const string SessionInvalid = "edge.session-invalid";
    /// <summary>The session was issued to a different clientId than the request envelope carries.</summary>
    public const string SessionClientMismatch = "edge.session-client-mismatch";
    /// <summary>Exception during authentication.</summary>
    public const string AuthError = "edge.auth-error";

    // ── dispatch (coarse code 10404) ──
    /// <summary>method does not exist.</summary>
    public const string MethodNotFound = "edge.method-not-found";

    // ── rate limiting (coarse code 10429) ──
    /// <summary>Too many requests (total limit).</summary>
    public const string RateLimited = "edge.rate-limited";
    /// <summary>Too many failed requests (failure limit).</summary>
    public const string FailureRateLimited = "edge.failure-rate-limited";

    // ── server-side configuration (coarse code 10500) ──
    /// <summary>IEdgeSignKeyProvider not registered.</summary>
    public const string SignServiceNotConfigured = "edge.sign-service-not-configured";
    /// <summary>INonceStore not registered - signature schemes fail closed without replay protection.</summary>
    public const string NonceStoreNotConfigured = "edge.nonce-store-not-configured";
    /// <summary>EdgeSessionManager not registered.</summary>
    public const string SessionServiceNotConfigured = "edge.session-service-not-configured";
}
