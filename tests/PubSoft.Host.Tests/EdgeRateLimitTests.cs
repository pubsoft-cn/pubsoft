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
        Assert.Equal(EdgeSubCodes.RateLimited, third.GetProperty("subCode").GetString());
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
        Assert.Equal(EdgeSubCodes.FailureRateLimited, third.GetProperty("subCode").GetString());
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

    // ── anti-partitioning regression tests (R7): unauthenticated envelope fields must not
    //    multiply quota or grow counter memory without bound ──

    private static EdgeRateLimitMiddleware CreateMiddleware(EdgeRateLimitOptions options, RequestDelegate? next = null)
    {
        next ??= context => context.Response.WriteAsync("{\"ok\":true,\"code\":\"OK\"}");
        return new EdgeRateLimitMiddleware(
            next,
            "/rpc",
            Microsoft.Extensions.Options.Options.Create(options),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EdgeRateLimitMiddleware>.Instance);
    }

    private static DefaultHttpContext CreateSignedShapeContext(string clientId, string method)
    {
        var json = $"{{\"clientId\":\"{clientId}\",\"method\":\"{method}\",\"scheme\":\"hmac\",\"params\":{{}}}}";
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/rpc";
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        context.Request.ContentLength = context.Request.Body.Length;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<bool> IsLimitedAsync(EdgeRateLimitMiddleware middleware, DefaultHttpContext context)
    {
        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        return body.Contains("10429", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rotating_Methods_Should_Hit_Aggregate_PerIp_Ceiling()
    {
        // Pre-fix: each rotated method minted a fresh clientId+scheme+method partition, so the
        // per-partition limit never engaged and a single IP could multiply its quota without bound.
        using var middleware = CreateMiddleware(new EdgeRateLimitOptions
        {
            HmacPermitLimit = 2,
            PerIpPermitLimit = 3,
            FailureRateLimitEnabled = false,
            WindowSeconds = 600,
        });

        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m0")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m1")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m2")));
        Assert.True(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m3")));
        Assert.True(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m4")));
    }

    [Fact]
    public async Task Rotating_ClientIds_Should_Collapse_Into_Shared_Ip_Bucket()
    {
        using var middleware = CreateMiddleware(new EdgeRateLimitOptions
        {
            HmacPermitLimit = 2,
            MaxClientIdsPerIp = 2,
            PerIpPermitLimit = 0,
            FailureRateLimitEnabled = false,
            WindowSeconds = 600,
        });

        // c1/c2 are admitted and use their own partitions (one use each - below the limit).
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c1", "m")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c2", "m")));
        // Further clientIds overflow the cardinality window and share one IP+scheme bucket:
        // two more fit the bucket limit, the third is rejected - pre-fix each rotated clientId
        // received a fresh partition and all five passed.
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c3", "m")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("c4", "m")));
        Assert.True(await IsLimitedAsync(middleware, CreateSignedShapeContext("c5", "m")));
    }

    [Fact]
    public async Task Rotating_ClientIds_Failures_Should_Hit_Aggregate_Failure_Ceiling()
    {
        // Pre-fix: every rotated clientId started a fresh failure partition, so signature probing
        // from one IP never tripped the failure limiter.
        using var middleware = CreateMiddleware(
            new EdgeRateLimitOptions
            {
                FailurePermitLimit = 100,
                PerIpFailurePermitLimit = 2,
                PerIpPermitLimit = 0,
                WindowSeconds = 600,
            },
            context => context.Response.WriteAsync("{\"ok\":false,\"code\":\"10500\",\"message\":\"x\"}"));

        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("f1", "m")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext("f2", "m")));
        Assert.True(await IsLimitedAsync(middleware, CreateSignedShapeContext("f3", "m")));
    }

    [Fact]
    public async Task Overlength_ClientIds_Should_Share_The_Ip_Fallback_Bucket()
    {
        using var middleware = CreateMiddleware(new EdgeRateLimitOptions
        {
            HmacPermitLimit = 2,
            PerIpPermitLimit = 0,
            FailureRateLimitEnabled = false,
            WindowSeconds = 600,
        });

        static string Long(char c) => new(c, 200);
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext(Long('a'), "m")));
        Assert.False(await IsLimitedAsync(middleware, CreateSignedShapeContext(Long('b'), "m")));
        Assert.True(await IsLimitedAsync(middleware, CreateSignedShapeContext(Long('c'), "m")));
    }

    [Fact]
    public async Task Total_Counters_Should_Stay_Bounded_Under_ClientId_Rotation()
    {
        using var middleware = CreateMiddleware(new EdgeRateLimitOptions
        {
            HmacPermitLimit = 1000,
            PerIpPermitLimit = 0,
            MaxPartitions = 4,
            MaxClientIdsPerIp = 1000,
            FailureRateLimitEnabled = false,
            WindowSeconds = 600,
        });

        for (var i = 0; i < 40; i++)
            await middleware.InvokeAsync(CreateSignedShapeContext($"c{i}", $"m{i}"));

        // 4 partitions + 1 shared overflow bucket - rotation cannot grow the dictionary further.
        Assert.True(GetTotalCounterCount(middleware) <= 5, $"expected at most 5 counter entries, got {GetTotalCounterCount(middleware)}");
    }

    private static int GetTotalCounterCount(EdgeRateLimitMiddleware middleware)
    {
        var counters = (System.Collections.ICollection)typeof(EdgeRateLimitMiddleware)
            .GetField("_totalCounters", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(middleware)!;
        return counters.Count;
    }
}
