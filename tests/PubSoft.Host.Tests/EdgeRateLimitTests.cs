using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.Edge;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EdgeRateLimitTests
{
    private sealed class AnyHandler : EdgeHandlerBase<EdgeRateLimitTests.AnyParams>
    {
        public override string Method => "t.call";
        public override EdgeAuthScheme[] Schemes => [EdgeAuthScheme.None];
        protected override Task<EdgeRpcResponse> ExecuteAsync(AnyParams p, EdgeContext ctx, CancellationToken ct)
            => Task.FromResult(Success(new { ok = true }));
    }

    private sealed class FailHandler : EdgeHandlerBase<AnyParams>
    {
        public override string Method => "t.fail";
        public override EdgeAuthScheme[] Schemes => [EdgeAuthScheme.None];
        protected override Task<EdgeRpcResponse> ExecuteAsync(AnyParams p, EdgeContext ctx, CancellationToken ct)
            => Task.FromResult(EdgeError.InternalError("boom"));
    }

    private sealed class AnyParams { }

    private static async Task<IHost> StartHostAsync(EdgeRateLimitOptions options)
    {
        return await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddEdgeGateway();
                    services.AddEdgeRateLimiting(o =>
                    {
                        o.Enabled = options.Enabled;
                        o.NonePermitLimit = options.NonePermitLimit;
                        o.FailureRateLimitEnabled = options.FailureRateLimitEnabled;
                        o.NoneFailurePermitLimit = options.NoneFailurePermitLimit;
                        o.WindowSeconds = options.WindowSeconds;
                        o.QueueLimit = options.QueueLimit;
                        o.FailureWindowSeconds = options.FailureWindowSeconds;
                    });
                    services.AddEdgeHandler<AnyHandler>();
                    services.AddEdgeHandler<FailHandler>();
                });
                web.Configure(app =>
                {
                    app.UseEdgeRateLimiting("/rpc");
                    app.UseEdgeGateway("/rpc");
                });
            })
            .StartAsync();
    }

    private static object Req(string method) => new
    {
        clientId = "c1",
        method,
        scheme = "none",
        timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        @params = new { },
    };

    private static async Task<JsonElement> PostAsync(HttpClient client, string method)
        => await (await client.PostAsJsonAsync("/rpc", Req(method), EdgeJsonOptions.Default))
            .Content.ReadFromJsonAsync<JsonElement>(EdgeJsonOptions.Default);

    [Fact]
    public async Task Total_Limit_Should_Return_10429_When_Exceeded()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions { NonePermitLimit = 2 });
        var client = host.GetTestClient();

        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
        var third = await PostAsync(client, "t.call");
        Assert.Equal("10429", third.GetProperty("code").GetString());
    }


    [Fact]
    public async Task Queue_Limit_Should_Hold_Excess_Request_For_Next_Window()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions
        {
            NonePermitLimit = 1,
            QueueLimit = 1,
            WindowSeconds = 1,
            FailureRateLimitEnabled = false,
        });
        var client = host.GetTestClient();
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());

        var queued = PostAsync(client, "t.call");
        var overflow = PostAsync(client, "t.call");
        var results = await Task.WhenAll(queued, overflow);

        Assert.Single(results, result => result.GetProperty("ok").GetBoolean());
        Assert.Single(results, result => result.GetProperty("code").GetString() == "10429");
    }



    [Fact]
    public async Task Queue_Wait_Should_Use_Injected_TimeProvider()
    {
        var time = new PubSoft.Testing.TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var options = Microsoft.Extensions.Options.Options.Create(new EdgeRateLimitOptions
        {
            NonePermitLimit = 1,
            QueueLimit = 1,
            WindowSeconds = 60,
            FailureRateLimitEnabled = false,
        });
        var nextCalls = 0;
        using var middleware = new EdgeRateLimitMiddleware(
            async context =>
            {
                Interlocked.Increment(ref nextCalls);
                await context.Response.WriteAsync("{}");
            },
            "/rpc",
            options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EdgeRateLimitMiddleware>.Instance,
            timeProvider: time);

        static DefaultHttpContext CreateContext()
        {
            var context = new DefaultHttpContext();
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/rpc";
            context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"clientId\":\"c1\",\"method\":\"t.call\",\"scheme\":\"none\",\"params\":{}}"));
            context.Request.ContentLength = context.Request.Body.Length;
            context.Response.Body = new MemoryStream();
            return context;
        }

        await middleware.InvokeAsync(CreateContext());
        var queued = middleware.InvokeAsync(CreateContext());
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(queued.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(60));
        await queued.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, nextCalls);
    }

    [Fact]
    public async Task Queue_Should_Release_Waiters_In_Fifo_Order()
    {
        var time = new PubSoft.Testing.TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var options = Microsoft.Extensions.Options.Options.Create(new EdgeRateLimitOptions
        {
            NonePermitLimit = 1,
            QueueLimit = 2,
            WindowSeconds = 60,
            FailureRateLimitEnabled = false,
        });
        using var middleware = new EdgeRateLimitMiddleware(
            async context => await context.Response.WriteAsync("{}"),
            "/rpc",
            options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EdgeRateLimitMiddleware>.Instance,
            timeProvider: time);

        await middleware.InvokeAsync(CreateRateLimitContext());
        var firstQueued = middleware.InvokeAsync(CreateRateLimitContext());
        await WaitForQueuedCountAsync(middleware, 1);
        var secondQueued = middleware.InvokeAsync(CreateRateLimitContext());
        await WaitForQueuedCountAsync(middleware, 2);
        var overflow = middleware.InvokeAsync(CreateRateLimitContext());

        await overflow.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(firstQueued.IsCompleted);
        Assert.False(secondQueued.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(60));
        await firstQueued.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(secondQueued.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(60));
        await secondQueued.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    private static DefaultHttpContext CreateRateLimitContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/rpc";
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"clientId\":\"c1\",\"method\":\"t.call\",\"scheme\":\"none\",\"params\":{}}"));
        context.Request.ContentLength = context.Request.Body.Length;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task WaitForQueuedCountAsync(EdgeRateLimitMiddleware middleware, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (GetQueuedCount(middleware) == expected)
                return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException($"Timed out waiting for Edge rate-limit queue count {expected}.");
    }

    private static int GetQueuedCount(EdgeRateLimitMiddleware middleware)
    {
        var counters = (System.Collections.IEnumerable)typeof(EdgeRateLimitMiddleware)
            .GetField("_totalCounters", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(middleware)!;
        var total = 0;
        foreach (var pair in counters)
        {
            var counter = pair.GetType().GetProperty("Value")!.GetValue(pair)!;
            total += (int)counter.GetType().GetProperty("QueuedCount")!.GetValue(counter)!;
        }
        return total;
    }


    [Fact]
    public async Task Canceled_Queued_Request_Should_Release_Queue_Slot()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions
        {
            NonePermitLimit = 1,
            QueueLimit = 1,
            WindowSeconds = 1,
            FailureRateLimitEnabled = false,
        });
        var client = host.GetTestClient();
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());

        using var canceled = new CancellationTokenSource();
        var canceledRequest = client.PostAsJsonAsync("/rpc", Req("t.call"), EdgeJsonOptions.Default, canceled.Token);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal("10429", (await PostAsync(client, "t.call")).GetProperty("code").GetString());

        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceledRequest);

        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Failure_Limit_Should_Count_Only_Failed_Calls()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions
        {
            NonePermitLimit = 100,
            NoneFailurePermitLimit = 2,
        });
        var client = host.GetTestClient();

        // 2 failures → 3rd should be failure-rate-limited
        await PostAsync(client, "t.fail");
        await PostAsync(client, "t.fail");
        var third = await PostAsync(client, "t.call");
        Assert.Equal("10429", third.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Successful_Calls_Should_Not_Count_As_Failures()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions
        {
            NonePermitLimit = 100,
            NoneFailurePermitLimit = 1,
        });
        var client = host.GetTestClient();

        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Disabled_Limit_Should_Pass_Through()
    {
        using var host = await StartHostAsync(new EdgeRateLimitOptions { Enabled = false, NonePermitLimit = 1 });
        var client = host.GetTestClient();
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
        Assert.True((await PostAsync(client, "t.call")).GetProperty("ok").GetBoolean());
    }
}
