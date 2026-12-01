using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Resilience.Http;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Wave-6 regressions: credential-bearing clients must not replay requests across origins
/// through silent redirect following, and bounded reads must cap the stream - not the buffer.
/// </summary>
public sealed class SecureRedirectWaveTests
{
    [Fact]
    public async Task DisableAutoRedirectsDoesNotFollowCrossOriginRedirect()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAtLeastAsync(buffer.AsMemory(), 1, false); // consume the request - content irrelevant
            var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest/meta-data\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(bytes);
        }, TestContext.Current.CancellationToken);

        var services = new ServiceCollection();
        services.AddHttpClient("secure").DisableAutoRedirects();
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        using var httpClient = factory.CreateClient("secure");
        using var response = await httpClient.GetAsync($"http://127.0.0.1:{port}/callback", TestContext.Current.CancellationToken);
        await acceptTask;

        // The redirect surfaces as a 302 the caller can inspect - it is never silently followed
        // (following would replay the request, credentials included, at the metadata endpoint).
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }

    [Fact]
    public async Task BoundedReadRejectsOversizedContentBeforeBuffering()
    {
        var content = new InfiniteContent();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => content.ReadAsByteArrayBoundedAsync(1024, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BoundedReadReturnsContentWithinCap()
    {
        var content = new StringContent("hello bounded world");
        var text = await content.ReadAsStringBoundedAsync(1024, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("hello bounded world", text);
    }

    [Fact]
    public async Task BoundedReadRejectsDeclaredOversizeBeforeReading()
    {
        var content = new StringContent(new string('x', 2048));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => content.ReadAsByteArrayBoundedAsync(1024, cancellationToken: TestContext.Current.CancellationToken));
    }

    private sealed class InfiniteContent : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var chunk = new byte[256];
            for (var i = 0; i < 64; i++)
                await stream.WriteAsync(chunk);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }
}
