using PubSoft.Auditing.EntityFrameworkCore;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore;
using PubSoft.Auditing;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>Body-capture wave: request/response excerpts flow through capture discipline
/// (eligibility, suppression, redaction, truncation) into snapshot and store.</summary>
public sealed class AuditBodyCaptureWaveTests
{
    // ── response capture ──

    [Fact]
    public async Task JsonResponseBodyIsCaptured()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("{\"ok\":true,\"id\":42}");
            },
            configure: options => options.CaptureResponseBody = true);

        Assert.Equal("{\"ok\":true,\"id\":42}", Assert.Single(sink.Snapshots).ResponseBody);
    }

    [Fact]
    public async Task JsonRequestBodyIsCapturedAndDownstreamStillReadsIt()
    {
        string? downstreamRead = null;
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                // The endpoint reads the body through the rewound buffered stream.
                using var reader = new StreamReader(ctx.Request.Body);
                downstreamRead = await reader.ReadToEndAsync();
                ctx.Response.StatusCode = StatusCodes.Status201Created;
            },
            configure: options => options.CaptureRequestBody = true,
            requestBody: "{\"name\":\"item-1\"}");

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.Equal("{\"name\":\"item-1\"}", snapshot.RequestBody);
        Assert.Equal("{\"name\":\"item-1\"}", downstreamRead);
    }

    [Fact]
    public async Task SensitivePathSuppressesBothDirections()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("{\"accessToken\":\"jwt-value\"}");
            },
            configure: options =>
            {
                options.CaptureRequestBody = true;
                options.CaptureResponseBody = true;
            },
            path: "/api/identity/login",
            requestBody: "{\"password\":\"p4ss\"}");

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.Equal(SensitiveDataRedactor.SuppressedBody, snapshot.RequestBody);
        Assert.Equal(SensitiveDataRedactor.SuppressedBody, snapshot.ResponseBody);
        Assert.DoesNotContain("jwt-value", snapshot.ResponseBody);
    }

    [Fact]
    public async Task SensitiveJsonFieldsAreRedactedAtAnyDepth()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(
                    "{\"user\":\"u1\",\"auth\":{\"refreshToken\":\"rt-abc\"},\"items\":[{\"token\":\"t-9\"}]}");
            },
            configure: options => options.CaptureResponseBody = true);

        var body = Assert.Single(sink.Snapshots).ResponseBody!;
        Assert.DoesNotContain("rt-abc", body);
        Assert.DoesNotContain("t-9", body);
        Assert.Contains("u1", body);
        Assert.Contains("***", body);
    }

    [Fact]
    public async Task CompressedResponseIsSkipped()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                ctx.Response.Headers.ContentEncoding = "gzip";
                await ctx.Response.WriteAsync("not-really-gzip-but-headered");
            },
            configure: options => options.CaptureResponseBody = true);

        Assert.Null(Assert.Single(sink.Snapshots).ResponseBody);
    }

    [Fact]
    public async Task BinaryContentTypeIsSkippedBothDirections()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/octet-stream";
                await ctx.Response.WriteAsync("binary-ish");
            },
            configure: options =>
            {
                options.CaptureRequestBody = true;
                options.CaptureResponseBody = true;
            },
            requestBody: "binary-request",
            requestContentType: "application/octet-stream");

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.Null(snapshot.RequestBody);
        Assert.Null(snapshot.ResponseBody);
    }

    [Fact]
    public async Task OversizedBodyIsTruncatedWithMarker()
    {
        var payload = "{\"data\":\"" + new string('x', 500) + "\"}";
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(payload);
            },
            configure: options =>
            {
                options.CaptureResponseBody = true;
                options.MaxCapturedBodyLength = 64;
            });

        var body = Assert.Single(sink.Snapshots).ResponseBody!;
        Assert.True(body.Length <= 64 + SensitiveDataRedactor.TruncationMarker.Length);
        Assert.EndsWith(SensitiveDataRedactor.TruncationMarker, body);
    }

    [Fact]
    public async Task LargeStreamingResponsePassesThroughIntactWhileCaptureStaysBounded()
    {
        var chunk = new string('y', 10_000);
        var (sink, context) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "text/plain";
                for (var i = 0; i < 10; i++)
                    await ctx.Response.WriteAsync(chunk);
            },
            configure: options => options.CaptureResponseBody = true);

        // Pass-through is lossless: all 100k characters reached the original stream.
        context.Response.Body.Position = 0;
        var passedThrough = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Equal(100_000, passedThrough.Length);

        // Capture stayed bounded at the character cap plus marker.
        var body = Assert.Single(sink.Snapshots).ResponseBody!;
        Assert.True(body.Length < 9_000, $"capture should be bounded, got {body.Length}");
    }

    [Fact]
    public async Task CaptureDefaultsOff()
    {
        var (sink, _) = await RunAsync(
            downstream: async ctx =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("{\"ok\":true}");
            },
            requestBody: "{\"in\":1}");

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.Null(snapshot.RequestBody);
        Assert.Null(snapshot.ResponseBody);
    }

    [Fact]
    public async Task BodilessRequestCapturesNothing()
    {
        var (sink, _) = await RunAsync(
            downstream: ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status201Created;
                return Task.CompletedTask;
            },
            configure: options => options.CaptureRequestBody = true);

        Assert.Null(Assert.Single(sink.Snapshots).RequestBody);
    }

    // ── redactor units ──

    [Fact]
    public void RedactJsonFieldsHandlesNestedObjectsAndArrays()
    {
        var redacted = SensitiveDataRedactor.RedactJsonFields(
            "{\"a\":{\"password\":\"p\"},\"b\":[{\"SECRET\":\"s\"}],\"keep\":\"v\"}");

        Assert.DoesNotContain("\"p\"", redacted);
        Assert.DoesNotContain("\"s\"", redacted);
        Assert.Contains("keep", redacted);
        Assert.Contains("v", redacted);
    }

    [Fact]
    public void RedactJsonFieldsFallsBackToPatternsForTruncatedJson()
    {
        // Mid-stream captures are unparseable - the credential in the fragment must still die.
        var fragment = "{\"user\":\"u1\",\"accessToken\":\"tok-live-value\",\"data\":\"truncated-mid";
        var redacted = SensitiveDataRedactor.RedactJsonFields(fragment);

        Assert.DoesNotContain("tok-live-value", redacted);
        Assert.Contains("u1", redacted);
    }

    [Fact]
    public void RedactJsonFieldsLeavesNonJsonUntouched()
    {
        const string plain = "plain text without structure";
        Assert.Equal(plain, SensitiveDataRedactor.RedactJsonFields(plain));
    }

    [Fact]
    public void RedactJsonFieldsDoesNotMangleProseMentioningSensitiveWords()
    {
        const string plain = "the token expired yesterday";
        Assert.Equal(plain, SensitiveDataRedactor.RedactJsonFields(plain));
    }

    // ── persistence ──

    [Fact]
    public async Task SinkPersistsBodies()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<BodyCtx>(options => options.UseSqlite(connection));
        services.AddSingleton<ITenantContext>(new BodyTenant(42));
        services.AddSingleton<PubSoft.Core.IIdGenerator>(PubSoft.Testing.TestIds.Shared);
        services.AddPubSoftEfCoreAuditPersistence<BodyCtx>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        // The scoped instance is owned by the injection scope - disposing it here would poison
        // every later resolution in this test.
        var setup = scope.ServiceProvider.GetRequiredService<BodyCtx>();
        await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var sink = scope.ServiceProvider.GetServices<IAuditSnapshotSink>()
            .OfType<EfCoreAuditSnapshotSink<BodyCtx>>().Single();
        var snapshot = new AuditRequestSnapshot(
            new AuditRequestContext(DateTimeOffset.UtcNow, "POST", "/orders"),
            new AuditBusinessContext("orders", "create", "Order", "o-1"),
            Success: true,
            StatusCode: 201,
            FailureCode: null,
            Duration: TimeSpan.FromMilliseconds(9),
            Changes: Array.Empty<AuditEntityChange>())
        {
            RequestBody = "{\"in\":1}",
            ResponseBody = "{\"out\":2}"
        };
        await sink.WriteAsync(snapshot, TestContext.Current.CancellationToken);

        await using var verification = scope.ServiceProvider.GetRequiredService<BodyCtx>();
        var row = await verification.Set<AuditLogRecord>().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("{\"in\":1}", row.RequestBody);
        Assert.Equal("{\"out\":2}", row.ResponseBody);
    }

    [Fact]
    public async Task QueryFiltersByHttpMethodAndPathPrefix()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<BodyCtx>(options => options.UseSqlite(connection));
        services.AddSingleton<ITenantContext>(new BodyTenant(42));
        services.AddSingleton<PubSoft.Core.IIdGenerator>(PubSoft.Testing.TestIds.Shared);
        services.AddPubSoftEfCoreAuditPersistence<BodyCtx>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        // The scoped instance is owned by the injection scope - disposing it here would poison
        // every later resolution in this test.
        var setup = scope.ServiceProvider.GetRequiredService<BodyCtx>();
        await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var sink = scope.ServiceProvider.GetServices<IAuditSnapshotSink>()
            .OfType<EfCoreAuditSnapshotSink<BodyCtx>>().Single();
        foreach (var (method, path) in new[] { ("POST", "/api/orders"), ("GET", "/api/orders/1"), ("POST", "/api/users") })
        {
            await sink.WriteAsync(new AuditRequestSnapshot(
                new AuditRequestContext(DateTimeOffset.UtcNow, method, path),
                new AuditBusinessContext("cat", "act"),
                Success: true, StatusCode: 200, FailureCode: null,
                Duration: TimeSpan.FromMilliseconds(1),
                Changes: Array.Empty<AuditEntityChange>()), TestContext.Current.CancellationToken);
        }

        var query = new AuditLogQueryService<BodyCtx>(scope.ServiceProvider.GetRequiredService<BodyCtx>());
        var ct = TestContext.Current.CancellationToken;
        var posts = await query.GetListAsync(new AuditLogQueryFilter { HttpMethod = "POST" }, ct);
        Assert.Equal(2, posts.TotalCount);
        var orderPrefix = await query.GetListAsync(new AuditLogQueryFilter { PathPrefix = "/api/orders" }, ct);
        Assert.Equal(2, orderPrefix.TotalCount);
        var combined = await query.GetListAsync(new AuditLogQueryFilter { HttpMethod = "GET", PathPrefix = "/api/orders" }, ct);
        Assert.Equal(1, combined.TotalCount);
        // The legacy parameter form keeps compiling and delegating - binary-stable surface.
        var legacy = await query.GetListAsync(subjectId: null, cancellationToken: ct);
        Assert.Equal(3, legacy.TotalCount);
    }

    // ── harness ──

    private static async Task<(TestSink Sink, DefaultHttpContext Context)> RunAsync(
        Func<HttpContext, Task> downstream,
        Action<AuditMiddlewareOptions>? configure = null,
        string path = "/api/records",
        string? requestBody = null,
        string? requestContentType = "application/json")
    {
        var scope = new AuditScope(new AuditChangeCollector());
        var sink = new TestSink();
        var services = new ServiceCollection()
            .AddSingleton<IAuditScope>(scope)
            .AddSingleton<IAuditSnapshotSink>(sink)
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = path;
        if (requestBody is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(requestBody);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
            context.Request.ContentType = requestContentType;
        }
        context.Response.Body = new MemoryStream();

        var options = new AuditMiddlewareOptions();
        configure?.Invoke(options);
        var middleware = new AuditMiddleware(async ctx =>
        {
            scope.SetBusiness(category: "R", action: "W");
            await downstream(ctx);
        }, options);

        await middleware.InvokeAsync(context);
        return (sink, context);
    }

    private sealed class TestSink : IAuditSnapshotSink
    {
        public List<AuditRequestSnapshot> Snapshots { get; } = [];
        public ValueTask WriteAsync(AuditRequestSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            Snapshots.Add(snapshot);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BodyTenant(long tenantId) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }

    private sealed class BodyCtx(DbContextOptions<BodyCtx> options, ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<BodyRow> Rows => Set<BodyRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<BodyRow>(entity => entity.HasKey(row => row.Id));
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }

    private sealed class BodyRow
    {
        public long Id { get; set; }
        public string? Name { get; set; }
    }
}
