using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PubSoft.Notifications;

/// <summary>Microsoft Teams incoming-webhook channel.</summary>
public sealed class TeamsWebhookChannel : INotificationChannel
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TeamsWebhookOptions _options;
    private readonly ILogger<TeamsWebhookChannel>? _logger;

    /// <summary>Creates the channel.</summary>
    public TeamsWebhookChannel(
        IHttpClientFactory httpClientFactory,
        IOptions<TeamsWebhookOptions> options,
        ILogger<TeamsWebhookChannel>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "teams";

    /// <inheritdoc />
    public async Task<NotificationResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_options.WebhookUrl))
            return NotificationResult.Fail("Teams webhook URL not configured");

        var themeColor = message.Severity switch
        {
            NotificationSeverity.Critical => "FF0000",
            NotificationSeverity.Warning => "FFA500",
            _ => "0078D7",
        };

        var card = new JsonObject
        {
            ["@type"] = "MessageCard",
            ["@context"] = "https://schema.org/extensions",
            ["themeColor"] = themeColor,
            ["title"] = message.Title ?? "Notification",
            ["text"] = message.Content,
        };

        if (!string.IsNullOrEmpty(message.Source))
            card["summary"] = $"[{message.Source}] {message.Title ?? message.Content}";

        try
        {
            var http = _httpClientFactory.CreateClient(NotificationChannelExtensions.TeamsHttpClientName);
            using var content = new StringContent(card.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(_options.WebhookUrl, content, cancellationToken).ConfigureAwait(false);

            if (resp.IsSuccessStatusCode)
            {
                _logger?.LogDebug("Teams notification sent.");
                return NotificationResult.Ok();
            }

            _logger?.LogError("Teams webhook returned HTTP {StatusCode}.", (int)resp.StatusCode);
            return NotificationResult.Fail($"HTTP {(int)resp.StatusCode}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError("Teams webhook failed with {ExceptionType}.", ex.GetType().Name);
            return NotificationResult.Fail("Teams webhook request failed.");
        }
    }
}

/// <summary>Teams incoming-webhook channel options.</summary>
public sealed class TeamsWebhookOptions
{
    /// <summary>Incoming-webhook URL.</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>
    /// Permits a plaintext <c>http</c> webhook URL. Non-loopback <c>http</c> is rejected
    /// unless this is set. Loopback endpoints are exempt for local development.
    /// </summary>
    public bool AllowInsecureUrl { get; set; }
}
