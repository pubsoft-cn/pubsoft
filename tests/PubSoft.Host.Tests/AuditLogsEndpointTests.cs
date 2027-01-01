using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.Auditing;
using PubSoft.Auditing.AspNetCore;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AuditLogsEndpointTests
{
    private sealed class TestTenant(long? id) : ITenantContext { public long? TenantId => id; }

    private sealed class TestCtx(DbContextOptions<TestCtx> o, ITenantContext t) : PubSoftDbContext(o, t)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            base.OnModelCreating(b);
            b.ConfigurePubSoftAuditPersistence();
        }
    }

    private sealed class SecondCtx(DbContextOptions<SecondCtx> o, ITenantContext t) : PubSoftDbContext(o, t)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            base.OnModelCreating(b);
            b.ConfigurePubSoftAuditPersistence();
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public required IHost Host { get; init; }
        public required HttpClient Client { get; init; }
        public required SqliteConnection KeepAlive { get; init; }
        public SqliteConnection? SecondKeepAlive { get; init; }
        public required string ConnectionString { get; init; }

        public async Task<long> SeedAsync(Action<AuditLogRecord> shape, string? path = null, bool entityChange = false)
        {
            using var scope = Host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TestCtx>();
            var row = new AuditLogRecord
            {
                Id = Testing.TestIds.Next(),
                HttpMethod = "GET",
                RequestPath = path ?? "/orders/1",
                Success = true,
                StatusCode = 200,
                StartedAt = DateTimeOffset.UtcNow,
                TenantId = null,
            };
            shape(row);
            if (entityChange)
            {
                row.EntityChanges.Add(new AuditEntityChangeRecord
                {
                    Id = Testing.TestIds.Next(),
                    AuditLogId = row.Id,
                    EntityType = "Order",
                    EntityId = "42",
                    Kind = AuditChangeKind.Updated,
                    ChangedAt = row.StartedAt,
                    PropertiesJson = "[\"Status\"]",
                });
            }

            db.Set<AuditLogRecord>().Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.StopAsync();
            Host.Dispose();
            KeepAlive.Dispose();
            if (SecondKeepAlive is not null) SecondKeepAlive.Dispose();
        }
    }

    private static async Task<Harness> StartAsync(
        long? tenantId = 7,
        Action<AuditQueryEndpointOptions>? configure = null,
        bool composite = false)
    {
        var connStr = $"Data Source=auditlogs{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var keepAlive = new SqliteConnection(connStr);
        keepAlive.Open();
        string? secondConnStr = null;
        SqliteConnection? secondKeepAlive = null;
        if (composite)
        {
            // composite hosts give each domain context its own physical store - sharing one
            // would collapse the domain separation the topology exists for
            secondConnStr = $"Data Source=auditlogs2nd{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            secondKeepAlive = new SqliteConnection(secondConnStr);
            secondKeepAlive.Open();
        }

        var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddSingleton<ITenantContext>(new TestTenant(tenantId));
                    services.AddDbContext<TestCtx>(o => o.UseSqlite(connStr));
                    services.AddPubSoftAuditQuery<TestCtx>();
                    if (composite)
                    {
                        services.AddDbContext<SecondCtx>(o => o.UseSqlite(secondConnStr!));
                        services.AddPubSoftAuditQuery<SecondCtx>();
                    }

                    services.AddRouting();
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapPubSoftAuditLogs<TestCtx>("/audit-logs", configure);
                        if (composite)
                            endpoints.MapPubSoftAuditLogs<SecondCtx>("/second/audit-logs", configure);
                    });
                });
            })
            .StartAsync();

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestCtx>();
            await db.Database.EnsureCreatedAsync();
            if (composite)
                await scope.ServiceProvider.GetRequiredService<SecondCtx>().Database.EnsureCreatedAsync();
        }

        return new Harness
        {
            Host = host,
            Client = host.GetTestClient(),
            KeepAlive = keepAlive,
            SecondKeepAlive = secondKeepAlive,
            ConnectionString = connStr,
        };
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpResponseMessage response)
    {
        var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return JsonDocument.Parse(content);
    }

    [Fact]
    public async Task ListReturnsSeededRowsWithCamelCaseWireShape()
    {
        await using var h = await StartAsync();
        await h.SeedAsync(r =>
        {
            r.SubjectId = "42";
            r.SubjectName = "operator";
            r.Category = "orders";
            r.Action = "created";
            r.TargetType = "Order";
        });

        var response = await h.Client.GetAsync("/audit-logs", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        using var doc = await GetJsonAsync(response);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("totalCount").GetInt64() >= 1);
        var item = root.GetProperty("items")[0];
        Assert.Equal("42", item.GetProperty("subjectId").GetString());
        Assert.Equal("orders", item.GetProperty("category").GetString());
        Assert.True(item.TryGetProperty("startedAt", out _));
        // null fields are omitted entirely, never emitted as null
        Assert.False(item.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task FiltersApplyThroughTheQueryString()
    {
        await using var h = await StartAsync();
        await h.SeedAsync(r => r.Category = "orders", path: "/orders/1");
        await h.SeedAsync(r => r.Category = "billing", path: "/billing/1");

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs?category=orders", TestContext.Current.CancellationToken));
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());

        using var kw = await GetJsonAsync(await h.Client.GetAsync("/audit-logs?keyword=billing", TestContext.Current.CancellationToken));
        Assert.Equal(1, kw.RootElement.GetProperty("totalCount").GetInt64());

        using var none = await GetJsonAsync(await h.Client.GetAsync("/audit-logs?category=nothing", TestContext.Current.CancellationToken));
        Assert.Equal(0, none.RootElement.GetProperty("totalCount").GetInt64());
    }

    [Fact]
    public async Task OperationMetadataFiltersApplyAndProjectThroughTheWire()
    {
        await using var h = await StartAsync();
        await h.SeedAsync(r =>
        {
            r.EntryPoint = "message";
            r.OperationName = "orders.order-placed.v1";
            r.CorrelationId = "corr-order-7";
        });
        await h.SeedAsync(r =>
        {
            r.EntryPoint = "job";
            r.OperationName = "nightly-cleanup";
            r.CorrelationId = "corr-job-7";
        });

        using var doc = await GetJsonAsync(await h.Client.GetAsync(
            "/audit-logs?entryPoint=message&operationName=orders.order-placed.v1&correlationId=corr-order-7",
            TestContext.Current.CancellationToken));

        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());
        var item = Assert.Single(doc.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("message", item.GetProperty("entryPoint").GetString());
        Assert.Equal("orders.order-placed.v1", item.GetProperty("operationName").GetString());
        Assert.Equal("corr-order-7", item.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData("/audit-logs?success=notabool", "success")]
    [InlineData("/audit-logs?skip=-x", "skip")]
    [InlineData("/audit-logs?take=abc", "take")]
    [InlineData("/audit-logs?startedAfter=not-a-date", "startedAfter")]
    [InlineData("/audit-logs?changeKind=Exploded", "changeKind")]
    [InlineData("/audit-logs?keywordMatch=fuzzy", "keywordMatch")]
    public async Task MalformedParametersAnswer400WithExplicitMessage(string url, string parameter)
    {
        await using var h = await StartAsync();
        var response = await h.Client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(parameter, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OversizedKeywordAndInvertedRangeAnswer400()
    {
        await using var h = await StartAsync();
        var longKeyword = new string('k', 201);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await h.Client.GetAsync($"/audit-logs?keyword={longKeyword}", TestContext.Current.CancellationToken)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await h.Client.GetAsync("/audit-logs?startedAfter=2026-01-02T00:00:00Z&startedBefore=2026-01-01T00:00:00Z", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task ExactEnumAndTypedValuesRoundTrip()
    {
        await using var h = await StartAsync();
        await h.SeedAsync(r => r.Success = true);
        await h.SeedAsync(r => { r.Success = false; r.StatusCode = 500; }, path: "/fail");

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs?success=false", TestContext.Current.CancellationToken));
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Equal("/fail", doc.RootElement.GetProperty("items")[0].GetProperty("requestPath").GetString());

        using var uncounted = await GetJsonAsync(await h.Client.GetAsync("/audit-logs?includeTotalCount=false", TestContext.Current.CancellationToken));
        Assert.Equal(-1, uncounted.RootElement.GetProperty("totalCount").GetInt64());
    }

    [Fact]
    public async Task DetailSuppressesSensitivePayloadsByDefault()
    {
        await using var h = await StartAsync();
        var id = await h.SeedAsync(r =>
        {
            r.Detail = "secret-detail";
            r.RequestBody = "secret-request";
            r.ResponseBody = "secret-response";
        }, entityChange: true);

        var response = await h.Client.GetAsync($"/audit-logs/{id}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await GetJsonAsync(response);
        var root = doc.RootElement;
        Assert.False(root.TryGetProperty("detail", out _));
        Assert.False(root.TryGetProperty("requestBody", out _));
        Assert.False(root.TryGetProperty("responseBody", out _));
        var change = root.GetProperty("entityChanges")[0];
        Assert.Equal("Order", change.GetProperty("entityType").GetString());
        Assert.Equal("Updated", change.GetProperty("kind").GetString());
        Assert.False(change.TryGetProperty("propertiesJson", out _));
    }

    [Fact]
    public async Task DetailExposesSensitivePayloadsWhenExplicitlyOptedIn()
    {
        await using var h = await StartAsync(configure: o => o.ExposeSensitivePayloads = true);
        var id = await h.SeedAsync(r =>
        {
            r.Detail = "secret-detail";
            r.RequestBody = "secret-request";
        }, entityChange: true);

        using var doc = await GetJsonAsync(await h.Client.GetAsync($"/audit-logs/{id}", TestContext.Current.CancellationToken));
        Assert.Equal("secret-detail", doc.RootElement.GetProperty("detail").GetString());
        Assert.Equal("secret-request", doc.RootElement.GetProperty("requestBody").GetString());
        Assert.Equal("[\"Status\"]", doc.RootElement.GetProperty("entityChanges")[0].GetProperty("propertiesJson").GetString());
    }

    [Fact]
    public async Task KeywordCannotProbeSuppressedPayloads()
    {
        await using var suppressed = await StartAsync();
        await suppressed.SeedAsync(r => r.Detail = "unique-probe-token");

        using var blind = await GetJsonAsync(await suppressed.Client.GetAsync(
            "/audit-logs?keyword=unique-probe-token", TestContext.Current.CancellationToken));
        Assert.Equal(0, blind.RootElement.GetProperty("totalCount").GetInt64());

        await using var exposed = await StartAsync(configure: o => o.ExposeSensitivePayloads = true);
        await exposed.SeedAsync(r => r.Detail = "unique-probe-token");
        using var sighted = await GetJsonAsync(await exposed.Client.GetAsync(
            "/audit-logs?keyword=unique-probe-token", TestContext.Current.CancellationToken));
        Assert.Equal(1, sighted.RootElement.GetProperty("totalCount").GetInt64());
    }

    [Fact]
    public async Task DetailAnswers404ForMissingRows()
    {
        await using var h = await StartAsync();
        var response = await h.Client.GetAsync("/audit-logs/123456789", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task TenantlessHostSeesNothingWithoutTheStaticOptIn()
    {
        await using var h = await StartAsync(tenantId: null);
        await h.SeedAsync(r => r.TenantId = 5);

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs", TestContext.Current.CancellationToken));
        Assert.Equal(0, doc.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Equal(0, doc.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task StaticIncludeAllTenantsOpensThePlatformSurface()
    {
        await using var h = await StartAsync(tenantId: null, configure: o => o.IncludeAllTenants = true);
        var id = await h.SeedAsync(r => r.TenantId = 5);

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs", TestContext.Current.CancellationToken));
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());

        using var detail = await GetJsonAsync(await h.Client.GetAsync($"/audit-logs/{id}", TestContext.Current.CancellationToken));
        Assert.Equal(5, detail.RootElement.GetProperty("tenantId").GetInt64());
    }

    [Fact]
    public async Task TenantScopedHostSeesOnlyOwnTenantRows()
    {
        await using var h = await StartAsync(tenantId: 7);
        var ownId = await h.SeedAsync(r => { });

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs", TestContext.Current.CancellationToken));
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());
        Assert.Equal(7, doc.RootElement.GetProperty("items")[0].GetProperty("tenantId").GetInt64());

        using var detail = await GetJsonAsync(await h.Client.GetAsync($"/audit-logs/{ownId}", TestContext.Current.CancellationToken));
        Assert.Equal(7, detail.RootElement.GetProperty("tenantId").GetInt64());
        // cross-tenant invisibility at the store level is proven in AuditQueryServiceWaveTests;
        // the endpoint is a pass-through over that same fail-closed scoping
    }

    [Fact]
    public async Task CompositeHostMapsOneEndpointPerDomainContext()
    {
        await using var h = await StartAsync(composite: true);
        await h.SeedAsync(r => r.Category = "primary");

        using var doc = await GetJsonAsync(await h.Client.GetAsync("/audit-logs", TestContext.Current.CancellationToken));
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt64());

        // the second domain store is empty - same wire shape, independent rows
        using var second = await GetJsonAsync(await h.Client.GetAsync("/second/audit-logs", TestContext.Current.CancellationToken));
        Assert.Equal(0, second.RootElement.GetProperty("totalCount").GetInt64());
    }

    [Fact]
    public async Task MappingWithoutRegisteredQueryServiceThrowsAtMapTime()
    {
        var connStr = $"Data Source=auditunmapped{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connStr);
        keepAlive.Open();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await new HostBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.ConfigureServices(services =>
                    {
                        services.AddSingleton<ITenantContext>(new TestTenant(null));
                        services.AddDbContext<TestCtx>(o => o.UseSqlite(connStr));
                        services.AddRouting();
                    });
                    web.Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapPubSoftAuditLogs<TestCtx>("/audit-logs"));
                    });
                })
                .StartAsync(TestContext.Current.CancellationToken);
        });
        Assert.Contains("AddPubSoftAuditQuery", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthorizationConventionsLandOnBothEndpoints()
    {
        // the composite convention builder must fan host conventions out to list AND detail -
        // a convention silently applying to only one of the pair is exactly the kind of
        // half-dead exposure this package exists to prevent
        var connStr = $"Data Source=auditauthz{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connStr);
        keepAlive.Open();

        using var host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddSingleton<ITenantContext>(new TestTenant(7));
                    services.AddDbContext<TestCtx>(o => o.UseSqlite(connStr));
                    services.AddPubSoftAuditQuery<TestCtx>();
                    services.AddRouting();
                });
                web.Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                        endpoints.MapPubSoftAuditLogs<TestCtx>("/audit-logs")
                            .RequireAuthorization("audit-readers"));
                });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        var dataSources = host.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>();
        var auditEndpoints = dataSources.SelectMany(ds => ds.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.Contains("audit-logs", StringComparison.Ordinal) == true)
            .ToArray();
        Assert.Equal(2, auditEndpoints.Length);
        Assert.All(auditEndpoints, e =>
            Assert.Contains(e.Metadata, m => m is Microsoft.AspNetCore.Authorization.IAuthorizeData));
    }
}
