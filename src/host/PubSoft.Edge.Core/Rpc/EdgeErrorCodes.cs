namespace PubSoft.Edge;

/// <summary>
/// Edge error codes -- the coarse category layer of the gateway error model.
///
/// The gateway always returns HTTP 200; the code lives in the response body and mirrors
/// HTTP status semantics (104xx client errors, 105xx server errors) so clients can make
/// coarse retry/escalation decisions. The code is a deliberate category, not a taxonomy:
/// many distinct error situations share one value. Programmatic detail travels in
/// <see cref="EdgeRpcResponse.SubCode"/> -- see <see cref="EdgeSubCodes"/> for the stable
/// machine-readable gateway vocabulary. Never parse the human-readable message.
/// </summary>
public static class EdgeErrorCodes
{
    /// <summary>Malformed request envelope or parameters (400 semantics).</summary>
    public const string BadRequest = "10400";
    /// <summary>Authentication missing or failed (401 semantics).</summary>
    public const string Unauthorized = "10401";
    /// <summary>Authenticated but not permitted (403 semantics).</summary>
    public const string Forbidden = "10403";
    /// <summary>Method or resource not found (404 semantics).</summary>
    public const string NotFound = "10404";
    /// <summary>Resource exists / state conflict (409 semantics).</summary>
    public const string Conflict = "10409";
    /// <summary>Request envelope exceeds the configured maximum size (413 semantics).</summary>
    public const string PayloadTooLarge = "10413";
    /// <summary>Too many requests (429 semantics).</summary>
    public const string RateLimited = "10429";
    /// <summary>Internal error (500 semantics).</summary>
    public const string InternalError = "10500";
    /// <summary>Service temporarily unavailable (503 semantics).</summary>
    public const string ServiceUnavailable = "10503";
    /// <summary>Request timed out (504 semantics).</summary>
    public const string GatewayTimeout = "10504";
}

/// <summary>
/// Edge error response helpers.
/// </summary>
public static class EdgeError
{
    /// <summary>400 - malformed request.</summary>
    public static EdgeRpcResponse BadRequest(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.BadRequest, message) with { SubCode = subCode };
    /// <summary>401 - missing or invalid credentials.</summary>
    public static EdgeRpcResponse Unauthorized(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.Unauthorized, message) with { SubCode = subCode };
    /// <summary>403 - authenticated but not permitted.</summary>
    public static EdgeRpcResponse Forbidden(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.Forbidden, message) with { SubCode = subCode };
    /// <summary>404 - resource not found.</summary>
    public static EdgeRpcResponse NotFound(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.NotFound, message) with { SubCode = subCode };
    /// <summary>409 - state conflict.</summary>
    public static EdgeRpcResponse Conflict(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.Conflict, message) with { SubCode = subCode };
    /// <summary>429 - rate limit exceeded.</summary>
    public static EdgeRpcResponse RateLimited(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.RateLimited, message) with { SubCode = subCode };
    /// <summary>500 - internal failure.</summary>
    public static EdgeRpcResponse InternalError(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.InternalError, message) with { SubCode = subCode };
    /// <summary>503 - downstream unavailable.</summary>
    public static EdgeRpcResponse ServiceUnavailable(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.ServiceUnavailable, message) with { SubCode = subCode };
    /// <summary>504 - downstream timeout.</summary>
    public static EdgeRpcResponse GatewayTimeout(string message, string? subCode = null) => EdgeRpcResponse.Error(EdgeErrorCodes.GatewayTimeout, message) with { SubCode = subCode };
}
