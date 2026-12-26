using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using PubSoft.Authentication.OAuthProviders;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OAuthTransportBoundaryWaveTests
{
    [Fact]
    public async Task WeChatAccessTokenRequestEncodesSecretsAndEmitsNoFactoryUriLogs()
    {
        var rawSecret = "sec+ret/with?";
        var appId = "wx+app/" + Guid.NewGuid().ToString("N");
        var handler = new RecordingHandler("""{"access_token":"token-1","expires_in":7200}""");
        var logs = new ListLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(logs);
        });
        services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new StubbingHandlerFilter(handler));
        services.AddSingleton<IOAuthChannelConfigProvider>(new StaticConfigProvider(new OAuthChannelConfig
        {
            AppId = appId,
            AppSecret = rawSecret,
        }));
        services.AddPubSoftOAuthProviders();
        using var serviceProvider = services.BuildServiceProvider();

        var result = await serviceProvider.GetRequiredService<IWeChatAccessTokenProvider>()
            .GetAsync(appId, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        var uri = Assert.Single(handler.Requests).Uri;
        Assert.Contains("secret=sec%2Bret%2Fwith%3F", uri);
        Assert.DoesNotContain(rawSecret, uri);
        Assert.Contains(logs.Messages, message => message.Contains("WeChat access_token", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(rawSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WeChatOAuthRequestEncodesSecretsAndAuthorizeScope()
    {
        var rawSecret = "sec+ret/with?";
        var handler = new RecordingHandler("""{"openid":"openid-1"}""");
        var provider = new WeChatOAuthProvider(
            new StaticConfigProvider(new OAuthChannelConfig { AppId = "wx+app", AppSecret = rawSecret }),
            new StaticAccessTokenProvider(),
            new HttpClient(handler));

        var authorize = await provider.GetAuthorizeUrlAsync(new OAuthAuthorizeUrlRequest
        {
            AppId = "wx+app",
            ChannelType = OAuthChannelTypes.OfficialAccount,
            RedirectUri = "https://client.example/callback?tenant=a b",
            Scope = "snsapi_userinfo+custom",
        }, TestContext.Current.CancellationToken);
        var exchange = await provider.ExchangeCodeAsync("wx+app", "code+1", OAuthChannelTypes.OfficialAccount, TestContext.Current.CancellationToken);

        Assert.True(authorize.Success, authorize.Message);
        Assert.Contains("scope=snsapi_userinfo%2Bcustom", authorize.AuthorizeUrl);
        Assert.True(exchange.Success, exchange.Message);
        var uri = Assert.Single(handler.Requests).Uri;
        Assert.Contains("secret=sec%2Bret%2Fwith%3F", uri);
        Assert.DoesNotContain(rawSecret, uri);
    }

    [Fact]
    public async Task GitHubUserInfoUsesBearerHeaderInsteadOfQueryToken()
    {
        var handler = new RecordingHandler(
            """{"access_token":"gh-secret-token","token_type":"bearer"}""",
            """{"id":12345,"login":"octocat"}""");
        var provider = new GitHubOAuthProvider(
            new StaticConfigProvider(new OAuthChannelConfig { AppId = "gh", AppSecret = "secret" }),
            new HttpClient(handler));

        var result = await provider.ExchangeCodeAsync("gh", "code", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("application/json", handler.Requests[0].Accept);
        Assert.Equal("Bearer", handler.Requests[1].AuthorizationScheme);
        Assert.Equal("gh-secret-token", handler.Requests[1].AuthorizationParameter);
        Assert.DoesNotContain("access_token=", handler.Requests[1].Uri);
    }

    private sealed class StaticConfigProvider(OAuthChannelConfig config) : IOAuthChannelConfigProvider
    {
        public Task<OAuthChannelConfig?> GetByAppIdAsync(string appId, CancellationToken ct = default) => Task.FromResult<OAuthChannelConfig?>(config);
        public Task<OAuthChannelConfig?> GetDefaultAsync(string provider, string channelType, CancellationToken ct = default) => Task.FromResult<OAuthChannelConfig?>(config);
        public Task<List<OAuthChannelConfig>> ListByProviderAsync(string provider, CancellationToken ct = default) => Task.FromResult(new List<OAuthChannelConfig> { config });
        public Task<List<OAuthChannelConfig>> ListAsync(CancellationToken ct = default) => Task.FromResult(new List<OAuthChannelConfig> { config });
    }

    private sealed class StaticAccessTokenProvider : IWeChatAccessTokenProvider
    {
        public Task<WeChatAccessTokenResult> GetAsync(string appId, CancellationToken ct = default)
            => Task.FromResult(WeChatAccessTokenResult.Ok("access-token"));
    }

    private sealed record CapturedRequest(string Uri, string? AuthorizationScheme, string? AuthorizationParameter, string? Accept);

    private sealed class RecordingHandler(params string[] bodies) : HttpMessageHandler
    {
        private int _index;
        public List<CapturedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter,
                request.Headers.Accept.ToString()));
            var body = bodies[Math.Min(_index++, bodies.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubbingHandlerFilter(HttpMessageHandler handler) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
            => builder =>
            {
                next(builder);
                builder.PrimaryHandler = handler;
            };
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public ConcurrentBag<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Messages);

        public void Dispose() { }

        private sealed class Logger(string categoryName, ConcurrentBag<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => messages.Add(categoryName + "|" + formatter(state, exception));
        }
    }
}
