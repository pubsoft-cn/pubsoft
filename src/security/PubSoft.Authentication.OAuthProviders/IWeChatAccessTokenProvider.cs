using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PubSoft.Resilience.Http;

namespace PubSoft.Authentication.OAuthProviders;

/// <summary>
/// WeChat global access_token provider (cached). Shared between <see cref="WeChatOAuthProvider"/>
/// and host code so a single cache prevents cgi-bin/token rate limits.
/// </summary>
public interface IWeChatAccessTokenProvider
{
    /// <summary>Gets the global access_token (2h lifetime, refreshed 5 min early). Cache is keyed per AppId.</summary>
    Task<WeChatAccessTokenResult> GetAsync(string appId, CancellationToken ct = default);
}

/// <summary>
/// Default implementation -- process-wide per-AppId cache (typed clients are transient, so the
/// cache intentionally lives in static state shared across resolutions).
/// </summary>
public sealed class WeChatAccessTokenProvider : IWeChatAccessTokenProvider
{

    private const int MaxCachedApps = 256;

    private static readonly ConcurrentDictionary<string, (string token, DateTime expiresAt)> _cache = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly IOAuthChannelConfigProvider _configProvider;
    private readonly HttpClient _httpClient;
    private readonly ILogger? _logger;

    /// <summary>Creates the provider over the host channel store.</summary>
    public WeChatAccessTokenProvider(
        IOAuthChannelConfigProvider configProvider,
        HttpClient httpClient,
        ILogger<WeChatAccessTokenProvider>? logger = null)
    {
        _configProvider = configProvider;
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<WeChatAccessTokenResult> GetAsync(string appId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return WeChatAccessTokenResult.Fail("AppId not provided");

        if (_cache.TryGetValue(appId, out var cached) && cached.expiresAt > _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(5))
            return WeChatAccessTokenResult.Ok(cached.token);

        var config = await _configProvider.GetByAppIdAsync(appId, ct).ConfigureAwait(false);
        if (config == null)
            return WeChatAccessTokenResult.Fail($"No channel config found for AppId={appId}");
        if (string.IsNullOrWhiteSpace(config.AppSecret))
            return WeChatAccessTokenResult.Fail($"Channel {appId} has no AppSecret configured");

        var url = $"https://api.weixin.qq.com/cgi-bin/token?grant_type=client_credential&appid={config.AppId}&secret={config.AppSecret}";
        var sw = Stopwatch.StartNew();
        using var httpResponse = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        var text = await httpResponse.Content.ReadAsStringBoundedAsync(64 * 1024, ct).ConfigureAwait(false);
        sw.Stop();
        _logger?.LogInformation("WeChat access_token appId={AppId} elapsed={Elapsed}ms", appId, sw.ElapsedMilliseconds);

        using var doc = System.Text.Json.JsonDocument.Parse(text);
        var response = doc.RootElement;
        var errCode = response.TryGetProperty("errcode", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.Number
            ? e.GetInt32() : 0;
        if (errCode != 0)
            return WeChatAccessTokenResult.Fail(
                response.TryGetProperty("errmsg", out var m) ? m.GetString() ?? "Failed to get access_token" : "Failed to get access_token");

        var token = response.TryGetProperty("access_token", out var t) ? t.GetString() ?? "" : "";
        if (token.Length == 0)
            return WeChatAccessTokenResult.Fail("Provider returned success without an access_token.");
        var expiresIn = response.TryGetProperty("expires_in", out var x) && x.ValueKind == System.Text.Json.JsonValueKind.Number
            ? x.GetInt32() : 7200;

        CacheToken(appId, token, _timeProvider.GetUtcNow().UtcDateTime.AddSeconds(expiresIn), _timeProvider.GetUtcNow().UtcDateTime);
        return WeChatAccessTokenResult.Ok(token);
    }

    // Bounded: app ids are caller-controlled - cache up to the cap, evict expired entries under
    // pressure, and skip caching entirely when still full; correctness never depends on caching.
    private static void CacheToken(string appId, string token, DateTime expiresAt, DateTime utcNow)
    {
        if (_cache.Count >= MaxCachedApps)
        {
            var now = utcNow;
            foreach (var pair in _cache)
            {
                if (pair.Value.expiresAt <= now)
                    _cache.TryRemove(pair.Key, out _);
            }
        }
        if (_cache.Count < MaxCachedApps)
            _cache[appId] = (token, expiresAt);
    }
}
