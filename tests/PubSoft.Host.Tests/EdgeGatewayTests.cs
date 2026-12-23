using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.Edge;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EdgeGatewayTests
{
    private const string Secret = "test-secret-32chars-minimum-000";

    private sealed class TestKeyProvider : IEdgeSignKeyProvider
    {
        public string? GetSecretKey(string clientId) => clientId == "test-client" ? Secret : null;
        public bool ShowSignDebug => true;
    }

    private sealed class StaticSchemePolicy(EdgeAuthScheme? scheme) : IEdgeSchemePolicy
    {
        public EdgeAuthScheme? GetAllowedScheme(string clientId) => scheme;
    }

    private sealed class EchoParams { public string? Text { get; set; } }

    private sealed class EchoHandler : EdgeHandlerBase<EchoParams>
    {
        public override string Method => "echo.test";
        public override EdgeAuthScheme[] Schemes => [EdgeAuthScheme.Hmac, EdgeAuthScheme.Session, EdgeAuthScheme.Md5];
        protected override Task<EdgeRpcResponse> ExecuteAsync(EchoParams p, EdgeContext ctx, CancellationToken ct)
            => Task.FromResult(Success(new { text = p.Text, clientId = ctx.ClientId, userId = ctx.UserId }));
    }

    private sealed class LoginParams { }
    private sealed class LoginHandler : EdgeHandlerBase<LoginParams>
    {
        public override string Method => "auth.login";
        public override EdgeAuthScheme[] Schemes => [EdgeAuthScheme.None];
        protected override Task<EdgeRpcResponse> ExecuteAsync(LoginParams p, EdgeContext ctx, CancellationToken ct)
            => Task.FromResult(Success(new { ok = true }));
    }

    private sealed class SchemeLockedHandler : EdgeHandlerBase<EchoParams>
    {
        public override string Method => "locked.method";
        public override EdgeAuthScheme[] Schemes => [EdgeAuthScheme.Session];
        protected override Task<EdgeRpcResponse> ExecuteAsync(EchoParams p, EdgeContext ctx, CancellationToken ct)
            => Task.FromResult(Success(new { ok = true }));
    }

    private static async Task<IHost> StartHostAsync(Action<IServiceCollection>? configure = null)
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddEdgeGateway();
                    services.AddEdgeInMemorySession();
                    services.AddSingleton<IEdgeSignKeyProvider, TestKeyProvider>();
                    services.AddSingleton<PubSoft.Security.INonceStore>(new PubSoft.Security.MemoryNonceStore());
                    services.AddEdgeHandler<EchoHandler>();
                    services.AddEdgeHandler<LoginHandler>();
                    services.AddEdgeHandler<SchemeLockedHandler>();
                    configure?.Invoke(services);
                });
                web.Configure(app => app.UseEdgeGateway("/rpc"));
            })
            .StartAsync();
        return host;
    }

    private static async Task<JsonElement> PostAsync(HttpClient client, object body)
    {
        var resp = await client.PostAsJsonAsync("/rpc", body, EdgeJsonOptions.Default);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>(EdgeJsonOptions.Default);
    }

    private static object SignedRequest(EdgeAuthScheme scheme, string method, object? parameters = null,
        long? timestamp = null, string? requestId = "r1", string? credential = null, string? nonceOverride = null)
    {
        var ts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var nonce = nonceOverride ?? $"n{Guid.NewGuid():N}";
        var cred = credential ?? (scheme == EdgeAuthScheme.Md5
            ? EdgeSigner.SignMd5(method, ts, nonce, requestId, parameters, Secret)
            : EdgeSigner.SignHmac(method, ts, nonce, requestId, parameters, Secret));
        return new
        {
            clientId = "test-client",
            method,
            scheme = scheme.ToString().ToLowerInvariant(),
            credential = cred,
            timestamp = ts,
            nonce,
            requestId,
            @params = parameters ?? new { },
        };
    }

    [Fact]
    public async Task Gateway_Hmac_Should_Dispatch_To_Handler()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }));
        Assert.True(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("hi", resp.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("test-client", resp.GetProperty("data").GetProperty("clientId").GetString());
        Assert.Equal("r1", resp.GetProperty("requestId").GetString());
    }

    [Fact]
    public async Task EdgeMalformedEnvelopeDoesNotEchoJsonException()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        using var content = new StringContent("{\"clientId\":", System.Text.Encoding.UTF8, "application/json");

        var httpResponse = await client.PostAsync("/rpc", content, TestContext.Current.CancellationToken);
        httpResponse.EnsureSuccessStatusCode();
        var resp = await httpResponse.Content.ReadFromJsonAsync<JsonElement>(EdgeJsonOptions.Default, TestContext.Current.CancellationToken);

        Assert.False(resp.GetProperty("ok").GetBoolean());
        Assert.Equal(EdgeSubCodes.MalformedEnvelope, resp.GetProperty("subCode").GetString());
        Assert.Equal("malformed request envelope", resp.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Gateway_Hmac_With_Invalid_Signature_Should_Return_10401()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }, credential: "bad"));
        Assert.False(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("10401", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.InvalidSignature, resp.GetProperty("subCode").GetString());
    }

    [Fact]
    public async Task Gateway_Md5_Should_Dispatch_To_Handler()
    {
        using var host = await StartHostAsync(services =>
            services.AddSingleton<IEdgeSchemePolicy>(new StaticSchemePolicy(EdgeAuthScheme.Md5)));
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Md5, "echo.test", new { text = "dev" }));
        Assert.True(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("dev", resp.GetProperty("data").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Gateway_Md5_Without_Pinning()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Md5, "echo.test", new { text = "dev" }));
        Assert.False(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("10401", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.SchemeNotAccepted, resp.GetProperty("subCode").GetString());
    }

    [Fact]
    public async Task Gateway_Hmac_Replayed_Nonce_Should_Be_Rejected()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var first = SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }, nonceOverride: "replay-fixed-nonce");
        var second = SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }, nonceOverride: "replay-fixed-nonce");
        var ok = await PostAsync(client, first);
        Assert.True(ok.GetProperty("ok").GetBoolean());
        var replayed = await PostAsync(client, second);
        Assert.False(replayed.GetProperty("ok").GetBoolean());
        Assert.Equal("10401", replayed.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.NonceReused, replayed.GetProperty("subCode").GetString()); // replay is a security signal, distinct from expiry
        Assert.Contains("replay", replayed.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Gateway_Hmac_Missing_Nonce_Should_Be_Rejected()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }, nonceOverride: ""));
        Assert.False(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("10401", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.MissingNonce, resp.GetProperty("subCode").GetString());
    }

    [Fact]
    public async Task Gateway_Md5_With_Invalid_Signature_Should_Return_10401()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Md5, "echo.test", new { text = "x" }, credential: "deadbeef"));
        Assert.Equal("10401", resp.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Gateway_Stale_Timestamp_Should_Return_10400()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var stale = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { }, timestamp: stale));
        Assert.Equal("10400", resp.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Gateway_Session_Should_Dispatch_With_Session_Context()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();

        var sessionManager = host.Services.GetRequiredService<EdgeSessionManager>();
        var key = await sessionManager.CreateAsync("test-client", "app", "jwt", userId: "u-9", ct: TestContext.Current.CancellationToken);

        var resp = await PostAsync(client, new
        {
            clientId = "test-client",
            method = "echo.test",
            scheme = "session",
            credential = key,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            @params = new { text = "hi" },
        });
        Assert.True(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("u-9", resp.GetProperty("data").GetProperty("userId").GetString());
    }

    [Fact]
    public async Task Gateway_Session_With_Invalid_Key_Should_Return_10401()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, new
        {
            clientId = "test-client",
            method = "echo.test",
            scheme = "session",
            credential = "bogus",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            @params = new { },
        });
        Assert.Equal("10401", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.SessionInvalid, resp.GetProperty("subCode").GetString()); // re-login-and-retry class, distinct from replay
    }

    [Fact]
    public async Task Gateway_None_Should_Dispatch_To_Login_Handler()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, new
        {
            clientId = "test-client",
            method = "auth.login",
            scheme = "none",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            @params = new { },
        });
        Assert.True(resp.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Gateway_Unknown_Method_Should_Return_10404()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "nope.missing"));
        Assert.Equal("10404", resp.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Gateway_Scheme_Rejected_By_Handler_Should_Return_10401()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "locked.method"));
        Assert.Equal("10401", resp.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Gateway_None_Scheme_On_Session_Only_Method_Should_Return_10401()
    {
        // Fail-closed: an anonymous scheme must not bypass a handler's declared schemes.
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, new
        {
            clientId = "test-client",
            method = "locked.method",
            scheme = "none",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            @params = new { },
        });
        Assert.Equal("10401", resp.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Gateway_Missing_ClientId_Should_Return_10400()
    {
        using var host = await StartHostAsync();
        var client = host.GetTestClient();
        var resp = await PostAsync(client, new { method = "echo.test", scheme = "none", @params = new { } });
        Assert.Equal("10400", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.MissingClientId, resp.GetProperty("subCode").GetString());
    }

    [Fact]
    public async Task Gateway_NonRpcPath_Should_Pass_Through()
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddEdgeGateway();
                    services.AddSingleton<IEdgeSignKeyProvider, TestKeyProvider>();
                });
                web.Configure(app =>
                {
                    app.UseEdgeGateway("/rpc");
                    app.Run(ctx => ctx.Response.WriteAsync("fallthrough"));
                });
            })
            .StartAsync(cancellationToken: TestContext.Current.CancellationToken);

        var resp = await host.GetTestClient().GetStringAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal("fallthrough", resp);
    }

    // ── envelope size cap (R8) ──

    [Fact]
    public async Task Gateway_Oversized_Envelope_Should_Return_10413()
    {
        using var host = await StartHostAsync(services => services.AddEdgeGateway(o => o.MaxEnvelopeBytes = 128));
        var client = host.GetTestClient();
        // A signed echo request serialized well beyond 128 bytes is rejected before parsing.
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = new string('x', 256) }));
        Assert.False(resp.GetProperty("ok").GetBoolean());
        Assert.Equal("10413", resp.GetProperty("code").GetString());
        Assert.Equal(EdgeSubCodes.PayloadTooLarge, resp.GetProperty("subCode").GetString());
    }

    [Fact]
    public async Task Gateway_Envelope_Within_Cap_Should_Still_Parse_On_Parse_Failure_Path()
    {
        using var host = await StartHostAsync(services => services.AddEdgeGateway(o => o.MaxEnvelopeBytes = 1024 * 1024));
        var client = host.GetTestClient();
        var resp = await PostAsync(client, SignedRequest(EdgeAuthScheme.Hmac, "echo.test", new { text = "hi" }));
        Assert.True(resp.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Gateway_Unknown_Length_Oversized_Envelope_Should_Return_10413()
    {
        // Chunked/undeclared bodies cannot use the Content-Length fast path - the bounded read
        // must stop at the cap instead of buffering the whole body.
        var services = new ServiceCollection();
        services.AddEdgeGateway(o => o.MaxEnvelopeBytes = 64);
        services.AddEdgeHandler<EchoHandler>();
        await using var provider = services.BuildServiceProvider();
        var middleware = new EdgeGatewayMiddleware(
            _ => Task.CompletedTask,
            "/rpc",
            Microsoft.Extensions.Options.Options.Create(new EdgeGatewayOptions { MaxEnvelopeBytes = 64 }));

        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/rpc";
        var oversized = System.Text.Encoding.UTF8.GetBytes(
            "{\"clientId\":\"test-client\",\"method\":\"echo.test\",\"scheme\":\"none\",\"params\":{\"" + new string('x', 256) + "\"}}");
        context.Request.Body = new MemoryStream(oversized);
        // No ContentLength - simulates an undeclared/chunked body.
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("10413", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gateway_Should_Not_Reparse_Envelope_Stashed_By_Upstream_Middleware()
    {
        // The rate-limit middleware parses the envelope once and hands it over via Items;
        // the gateway must reuse it rather than reading the body a second time.
        var services = new ServiceCollection();
        services.AddEdgeGateway();
        services.AddSingleton<IEdgeSignKeyProvider, TestKeyProvider>();
        services.AddSingleton<PubSoft.Security.INonceStore>(new PubSoft.Security.MemoryNonceStore());
        services.AddEdgeHandler<LoginHandler>();
        await using var provider = services.BuildServiceProvider();

        var stashed = new EdgeRpcRequest
        {
            ClientId = "test-client",
            Method = "auth.login",
            Scheme = EdgeAuthScheme.None,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        var middleware = new EdgeGatewayMiddleware(
            _ => Task.CompletedTask,
            "/rpc",
            Microsoft.Extensions.Options.Options.Create(new EdgeGatewayOptions()));

        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/rpc";
        // Deliberately invalid JSON in the body: when the stash is honored the body is never read.
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not json"));
        context.Request.ContentLength = 8;
        context.Response.Body = new MemoryStream();

        // Stash through the real internal key (InternalsVisibleTo is not granted - reflection).
        var itemKey = typeof(PubSoft.Edge.EdgeGatewayMiddleware).Assembly
            .GetType("PubSoft.Edge.EdgeEnvelopeReader")!
            .GetField("ParsedRequestItemKey", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        context.Items[itemKey] = stashed;

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        using var doc = JsonDocument.Parse(context.Response.Body);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }
}
