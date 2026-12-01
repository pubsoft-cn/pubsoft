namespace PubSoft.Resilience.Http;

/// <summary>Per-request opt-out for the resilience handler's retry policy.</summary>
public static class HttpResilienceRequestExtensions
{
    private static readonly HttpRequestOptionsKey<bool> NonRetryableKey = new("PubSoft.Resilience.NonRetryable");

    /// <summary>
    /// Marks the request as non-retryable regardless of method idempotency. Use for operations
    /// whose first attempt may consume server-side state - e.g. one-time authorization-code
    /// exchange, where a retry after a lost response can never reproduce the original outcome.
    /// </summary>
    public static void MarkNonRetryable(this HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Options.Set(NonRetryableKey, true);
    }

    internal static bool IsNonRetryable(HttpRequestMessage request)
        => request.Options.TryGetValue(NonRetryableKey, out bool marked) && marked;
}
