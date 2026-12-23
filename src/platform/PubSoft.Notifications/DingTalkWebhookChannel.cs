using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.Resilience.Http;

namespace PubSoft.Notifications;

/// <summary>DingTalk robot webhook channel. When <see cref="DingTalkWebhookOptions.Secret"/> is set the request is signed per the DingTalk robot spec.</summary>
public sealed class DingTalkWebhookChannel : INotificationChannel
{
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly DingTalkWebhookOptions _options;
    private readonly ILogger<DingTalkWebhookChannel>? _logger;

    /// <summary>Creates the channel.</summary>
    public DingTalkWebhookChannel(
        IHttpClientFactory httpClientFactory,
        IOptions<DingTalkWebhookOptions> options,
        ILogger<DingTalkWebhookChannel>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "dingtalk";

    /// <inheritdoc />
    public async Task<NotificationResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_options.WebhookUrl))
            return NotificationResult.Fail("DingTalk webhook URL not configured");

        var text = message.Title is not null
            ? $"**{message.Title}**\n\n{message.Content}"
            : message.Content;
        if (!string.IsNullOrEmpty(_options.KeywordPrefix))
            text = _options.KeywordPrefix + text;

        var payload = new JsonObject
        {
            ["msgtype"] = "text",
            ["text"] = new JsonObject { ["content"] = text },
        };

        try
        {
            var uri = new Uri(_options.WebhookUrl, UriKind.Absolute);
            if (!string.IsNullOrEmpty(_options.Secret))
            {
                var timestamp = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                var sign = ComputeSign(timestamp, _options.Secret);
                var builder = new UriBuilder(uri);
                var query = builder.Query.TrimStart('?');
                builder.Query = string.IsNullOrEmpty(query)
                    ? $"timestamp={timestamp}&sign={Uri.EscapeDataString(sign)}"
                    : $"{query}&timestamp={timestamp}&sign={Uri.EscapeDataString(sign)}";
                uri = builder.Uri;
            }

            var http = _httpClientFactory.CreateClient(NotificationChannelExtensions.DingTalkHttpClientName);
            using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(uri, content, cancellationToken).ConfigureAwait(false);
            // Success requires BOTH a successful HTTP status and the vendor success code - a
            // proxy or upstream failure can return an error status with an errcode-shaped body,
            // and reporting success there suppresses retries of a notification never delivered.
            if (!resp.IsSuccessStatusCode)
            {
                _logger?.LogWarning("DingTalk webhook returned HTTP {StatusCode}", (int)resp.StatusCode);
                return NotificationResult.Fail($"http-{(int)resp.StatusCode}");
            }

            var body = await resp.Content.ReadAsStringBoundedAsync(65536, cancellationToken).ConfigureAwait(false);
            var node = JsonNode.Parse(body);
            var errcode = node?["errcode"]?.GetValue<int>();

            if (errcode == 0)
            {
                _logger?.LogDebug("DingTalk notification sent.");
                return NotificationResult.Ok();
            }

            _logger?.LogError("DingTalk returned provider error code {ErrorCode}.", errcode);
            return NotificationResult.Fail(errcode is null
                ? "DingTalk returned an invalid response."
                : $"DingTalk provider error code {errcode}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError("DingTalk webhook failed with {ExceptionType}.", ex.GetType().Name);
            return NotificationResult.Fail("DingTalk webhook request failed.");
        }
    }

    private static string ComputeSign(long timestamp, string secret)
    {
        var stringToSign = $"{timestamp}\n{secret}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
    }
}

/// <summary>DingTalk robot webhook channel options - DingTalk webhook settings.</summary>
public sealed class DingTalkWebhookOptions
{
    /// <summary>Webhook URL including the access token.</summary>
    public string WebhookUrl { get; set; } = "";
    /// <summary>Optional HMAC secret for signed webhooks.</summary>
    public string Secret { get; set; } = "";

    /// <summary>
    /// Optional prefix prepended verbatim to every message body. DingTalk custom robots configured
    /// with the "keyword" security mode reject any message that does not contain the keyword;
    /// set this to the keyword (e.g. <c>"alert "</c>) so every notification passes. The value is
    /// prepended as-is -- include any desired separator in it.
    /// </summary>
    public string KeywordPrefix { get; set; } = "";

    /// <summary>
    /// Permits a plaintext <c>http</c> webhook URL. Signed DingTalk requests embed the
    /// signature in the query -- non-loopback <c>http</c> is rejected unless this is set.
    /// Loopback endpoints are exempt for local development.
    /// </summary>
    public bool AllowInsecureUrl { get; set; }
}
