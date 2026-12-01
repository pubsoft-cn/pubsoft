using Microsoft.Extensions.DependencyInjection;

namespace PubSoft.Resilience.Http;

/// <summary>
/// Redirect policy for credential-bearing HTTP clients. HttpClientHandler follows redirects
/// automatically across origins - a compromised or misconfigured endpoint can redirect the
/// client to an attacker host and the request (with client secrets in the body, bearer tokens
/// in headers, or webhook secrets in the URL) is replayed there. Credential-bearing clients
/// must not follow redirects silently.
/// </summary>
public static class SecureRedirectHttpClientBuilderExtensions
{
    /// <summary>
    /// Disables automatic redirect following for the named/typed client. Redirect responses
    /// surface as 3xx results the caller must handle explicitly - they are never re-sent
    /// with credentials attached. Intended for token endpoints, webhook channels and any
    /// client whose requests carry credentials.
    /// </summary>
    public static IHttpClientBuilder DisableAutoRedirects(this IHttpClientBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
        });
    }
}
