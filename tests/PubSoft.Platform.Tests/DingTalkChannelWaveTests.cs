using System.Net;
using Microsoft.Extensions.Options;
using PubSoft.Notifications;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Wave-9 regression: DingTalk success requires BOTH a successful HTTP status and the vendor
/// errcode - a proxy failure returning an errcode-shaped body must not suppress retries.
/// </summary>
public sealed class DingTalkChannelWaveTests
{
    [Fact]
    public async Task ErrorStatusWithSuccessShapedBodyIsFailure()
    {
        var channel = CreateChannel(HttpStatusCode.ServiceUnavailable, "{\"errcode\":0}");
        var result = await channel.SendAsync(new NotificationMessage("c", source: "tests"), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task SuccessStatusWithVendorErrcodeIsSuccess()
    {
        var channel = CreateChannel(HttpStatusCode.OK, "{\"errcode\":0}");
        var result = await channel.SendAsync(new NotificationMessage("c", source: "tests"), TestContext.Current.CancellationToken);
        Assert.True(result.Success);
    }

    [Fact]
    public async Task SuccessStatusWithVendorErrorIsFailure()
    {
        var channel = CreateChannel(HttpStatusCode.OK, "{\"errcode\":310000,\"errmsg\":\"bad\"}");
        var result = await channel.SendAsync(new NotificationMessage("c", source: "tests"), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
    }

    private static DingTalkWebhookChannel CreateChannel(HttpStatusCode status, string body)
    {
        var handler = new StubHandler(status, body);
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://oapi.dingtalk.test") };
        var factory = new StubFactory(client);
        return new DingTalkWebhookChannel(factory, Options.Create(new DingTalkWebhookOptions
        {
            WebhookUrl = "https://oapi.dingtalk.test/robot/send?access_token=x",
        }));
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
    }

    private sealed class StubFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
