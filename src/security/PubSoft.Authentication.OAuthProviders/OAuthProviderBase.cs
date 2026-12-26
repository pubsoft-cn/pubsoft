using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

using PubSoft.Resilience.Http;

namespace PubSoft.Authentication.OAuthProviders;

/// <summary>
/// Base class for OAuth providers: channel credential resolution plus reflection-free JSON helpers.
/// Derived classes implement the provider-specific API calls.
/// </summary>
public abstract class OAuthProviderBase : IOAuthProvider
{
    /// <summary>Host channel-config store.</summary>
    protected readonly IOAuthChannelConfigProvider ConfigProvider;
    /// <summary>HTTP client for provider calls.</summary>
    protected readonly HttpClient HttpClient;
    /// <summary>Optional logger.</summary>
    protected readonly ILogger? Logger;

    /// <summary>Upstream response body cap -- a hostile or broken provider must not stream unbounded data into memory (1 MiB covers any OAuth JSON payload).</summary>
    private const int MaxResponseBytes = 1_048_576;

    /// <summary>Creates the provider base.</summary>
    protected OAuthProviderBase(
        IOAuthChannelConfigProvider configProvider,
        HttpClient httpClient,
        ILogger? logger = null)
    {
        ConfigProvider = configProvider;
        HttpClient = httpClient;
        Logger = logger;
    }

    /// <summary>Provider name (OAuthProviderNames).</summary>
    public abstract string Provider { get; }

    /// <summary>Whether the provider handles the channel type; true = all.</summary>
    public virtual bool SupportsChannelType(string channelType) => true;

    /// <summary>Builds the authorize redirect URL.</summary>
    public abstract Task<OAuthAuthorizeUrlResult> GetAuthorizeUrlAsync(OAuthAuthorizeUrlRequest request, CancellationToken ct = default);
    /// <summary>Exchanges an authorization code for identity.</summary>
    public abstract Task<OAuthCodeExchangeResult> ExchangeCodeAsync(string appId, string code, string? channelType = null, CancellationToken ct = default);
    /// <summary>Fetches user info with an access token.</summary>
    public abstract Task<OAuthUserInfoResult> GetUserInfoAsync(string appId, string accessToken, CancellationToken ct = default);

    /// <summary>Phone numbers are opt-in; providers that support it override this - Fetches a phone number (providers that support it; default = unsupported).</summary>
    public virtual Task<OAuthPhoneResult> GetPhoneNumberAsync(string appId, string code, CancellationToken ct = default)
        => Task.FromResult(OAuthPhoneResult.Fail("This provider does not support phone-number retrieval"));

    /// <summary>Extracts a string field; numeric and boolean JSON values are returned as their raw text
    /// (several providers emit ids as numbers rather than strings).</summary>
    protected static string? GetString(JsonElement elem, string name) =>
        !elem.TryGetProperty(name, out var p) ? null : p.ValueKind switch
        {
            JsonValueKind.String => p.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.GetRawText(),
            _ => null,
        };

    /// <summary>Reads an integer field with a default.</summary>
    protected static int GetInt(JsonElement elem, string name, int defaultValue = 0) =>
        elem.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : defaultValue;

    /// <summary>Resolves channel credentials for the given AppId; fails closed when missing.</summary>
    protected virtual async Task<OAuthChannelConfig> ResolveConfigAsync(string appId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new InvalidOperationException($"{Provider} login failed: AppId not provided");

        var config = await ConfigProvider.GetByAppIdAsync(appId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{Provider} login failed: no channel config found for AppId={appId}");

        if (string.IsNullOrWhiteSpace(config.AppSecret))
            throw new InvalidOperationException($"{Provider} login failed: channel {appId} has no AppSecret configured");

        return config;
    }

    /// <summary>GET a URL and parse the JSON body without any serializer metadata.</summary>
    protected async Task<JsonElement> FetchJsonAsync(string url, CancellationToken ct)
        => await FetchJsonAsync(url, nonRetryable: false, ct).ConfigureAwait(false);

    /// <summary>Fetches a JSON document from the provider endpoint.</summary>
    /// <param name="url">Endpoint URL.</param>
    /// <param name="nonRetryable">When true, marks the request non-retryable for operations that
    /// consume server-side state on the first attempt (e.g. one-time authorization codes).</param>
    /// <param name="ct">Cancellation token.</param>
    protected async Task<JsonElement> FetchJsonAsync(string url, bool nonRetryable, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (nonRetryable)
            request.MarkNonRetryable();
        using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"OAuth provider endpoint returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
        var text = await ReadBoundedStringAsync(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    /// <summary>POST a body and parse the JSON response without any serializer metadata.</summary>
    protected async Task<JsonElement> PostJsonAsync(string url, HttpContent body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
        // Several compliant-but-non-JSON-by-default token endpoints (notably GitHub) return
        // form-encoded bodies unless the client states JSON affinity explicitly.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        // A non-success status is never a successful token/user-info exchange - parsing the
        // error body as if it were a payload can manufacture empty-but-successful results.
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"OAuth provider endpoint returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
        var text = await ReadBoundedStringAsync(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    /// <summary>Send a request and parse the JSON response without any serializer metadata.</summary>
    protected async Task<JsonElement> SendJsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        // A non-success status is never a successful token/user-info exchange - parsing the
        // error body as if it were a payload can manufacture empty-but-successful results.
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"OAuth provider endpoint returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
        var text = await ReadBoundedStringAsync(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Bounded response-body read on the raw network stream - callers must request
    /// <see cref="HttpCompletionOption.ResponseHeadersRead"/> so the cap applies before
    /// HttpClient buffers the payload. Throws InvalidDataException past the cap; grows in
    /// chunks so small responses do not allocate the full bound.
    /// </summary>
    private static async Task<string> ReadBoundedStringAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using (response)
        {
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new InvalidDataException($"OAuth provider response exceeded {MaxResponseBytes} bytes");
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var chunks = new List<byte[]>();
            var total = 0;
            while (true)
            {
                var chunk = new byte[Math.Min(8192, MaxResponseBytes + 1 - total)];
                var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false);
                if (read <= 0)
                    break;
                total += read;
                if (total > MaxResponseBytes)
                    throw new InvalidDataException($"OAuth provider response exceeded {MaxResponseBytes} bytes");
                chunks.Add(read == chunk.Length ? chunk : chunk[..read]);
            }

            var bytes = new byte[total];
            var offset = 0;
            foreach (var chunk in chunks)
            {
                chunk.CopyTo(bytes, offset);
                offset += chunk.Length;
            }
            return System.Text.Encoding.UTF8.GetString(bytes, 0, total);
        }
    }
}
