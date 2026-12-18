using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore;
using PubSoft.Auditing;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore.Auditing;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>Pilot-feedback wave: row-requirement escape hatch, path exclusion, widened
/// sensitive-field coverage, change-kind filtering.</summary>
public sealed class AuditRowRequirementWaveTests
{
    // ── RequireRow escape hatch ──

    [Fact]
    public async Task EvidenceFreePostSuccessProducesNoRowByDefault()
    {
        // The suppression is deliberate: success + no changes + no business semantics = noise.
        var sink = await RunAsync(metadata: null);
        Assert.Empty(sink.Snapshots);
    }

    [Fact]
    public async Task AuditRowRequiredMetadataForcesRowForEvidenceFreePost()
    {
        // RPC-style operations (POST /export, /trigger-x) carry forensic value even when the
        // EF tracker observed nothing - the endpoint declares coverage declaratively.
        var sink = await RunAsync(metadata: new AuditRowRequiredAttribute());
        var snapshot = Assert.Single(sink.Snapshots);
        Assert.Equal("/api/search", snapshot.Request.RequestPath);
        Assert.True(snapshot.Success);
    }

    [Fact]
    public async Task AuditRowRequiredOverridesGetSuppression()
    {
        var sink = await RunAsync(metadata: new AuditRowRequiredAttribute(), method: "GET");
        Assert.Single(sink.Snapshots);
    }

    // ── path exclusion ──

    [Fact]
    public async Task ExcludedPathBypassesRowAndCapture()
    {
        var scope = new AuditScope(new AuditChangeCollector());
        var sink = new TestSink();
        var services = new ServiceCollection()
            .AddSingleton<IAuditScope>(scope)
            .AddSingleton<IAuditSnapshotSink>(sink)
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "GET";
        context.Request.Path = "/health/live";
        var downstreamRan = false;
        var middleware = new AuditMiddleware(ctx =>
        {
            downstreamRan = true;
            // No behavioral cliff: endpoint helpers touching the scope on excluded paths
            // must not throw - the scope is initialized yet inert.
            scope.SetBusiness(action: "harmless-here");
            return Task.CompletedTask;
        }, new AuditMiddlewareOptions
        {
            CaptureResponseBody = true,
            ExcludedPathPrefixes = { "/health" }
        });

        await middleware.InvokeAsync(context);

        Assert.True(downstreamRan);
        Assert.Empty(sink.Snapshots);
    }

    [Fact]
    public async Task NonExcludedPathStillAudits()
    {
        var sink = await RunAsync(
            metadata: new AuditRowRequiredAttribute(),
            path: "/api/orders",
            excludedPrefix: "/health");
        Assert.Single(sink.Snapshots);
    }

    // ── sensitive field coverage ──

    [Theory]
    [InlineData("appSecret")]
    [InlineData("accessKeySecret")]
    [InlineData("accessKey")]
    [InlineData("pat")]
    public void ChannelCredentialShapesAreRedacted(string field)
    {
        var redacted = SensitiveDataRedactor.RedactJsonFields(
            "{\"" + field + "\":\"live-value\",\"keep\":\"v\"}");
        Assert.DoesNotContain("live-value", redacted);
        Assert.Contains("keep", redacted);
    }

    // ── change-kind filtering ──

    [Fact]
    public async Task QueryFiltersByChangeKind()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<KindCtx>(options => options.UseSqlite(connection));
        services.AddSingleton<ITenantContext>(new KindTenant(42));
        services.AddSingleton<PubSoft.Core.IIdGenerator>(PubSoft.Testing.TestIds.Shared);
        services.AddPubSoftEfCoreAuditPersistence<KindCtx>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var setup = scope.ServiceProvider.GetRequiredService<KindCtx>();
        await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var sink = scope.ServiceProvider.GetServices<IAuditSnapshotSink>()
            .OfType<EfCoreAuditSnapshotSink<KindCtx>>().Single();
        foreach (var kind in new[] { AuditChangeKind.Created, AuditChangeKind.Updated })
        {
            await sink.WriteAsync(new AuditRequestSnapshot(
                new AuditRequestContext(DateTimeOffset.UtcNow, "POST", "/api/x"),
                new AuditBusinessContext("c", "a"),
                Success: true, StatusCode: 200, FailureCode: null,
                Duration: TimeSpan.FromMilliseconds(1),
                Changes:
                [
                    new AuditEntityChange("Order", "1", kind, DateTimeOffset.UtcNow,
                        Array.Empty<PubSoft.Auditing.AuditPropertyChange>())
                ]), TestContext.Current.CancellationToken);
        }

        var query = new AuditLogQueryService<KindCtx>(scope.ServiceProvider.GetRequiredService<KindCtx>());
        var created = await query.GetListAsync(
            new AuditLogQueryFilter { ChangeKind = AuditChangeKind.Created }, TestContext.Current.CancellationToken);
        Assert.Equal(1, created.TotalCount);
        var all = await query.GetListAsync(new AuditLogQueryFilter(), TestContext.Current.CancellationToken);
        Assert.Equal(2, all.TotalCount);
    }

    // ── harness ──

    private static async Task<TestSink> RunAsync(
        object? metadata,
        string method = "POST",
        string path = "/api/search",
        string? excludedPrefix = null)
    {
        var scope = new AuditScope(new AuditChangeCollector());
        var sink = new TestSink();
        var services = new ServiceCollection()
            .AddSingleton<IAuditScope>(scope)
            .AddSingleton<IAuditSnapshotSink>(sink)
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = method;
        context.Request.Path = path;
        if (metadata is not null)
        {
            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(metadata),
                "test-endpoint"));
        }
        var options = new AuditMiddlewareOptions();
        if (excludedPrefix is not null)
            options.ExcludedPathPrefixes.Add(excludedPrefix);
        // The endpoint is a pure read-in-disguise: succeeds, changes nothing, declares nothing.
        var middleware = new AuditMiddleware(_ => Task.CompletedTask, options);
        await middleware.InvokeAsync(context);
        return sink;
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

    private sealed class KindTenant(long tenantId) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }

    private sealed class KindCtx(DbContextOptions<KindCtx> options, ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }
}
