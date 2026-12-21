using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore.Docs;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class ApiDocsCatalogTests
{
    [Fact]
    public async Task DevelopmentOnly_MapsNothingOutsideDevelopment()
    {
        await using var app = await BuildApp(_ => { });

        var paths = RoutePaths(app);
        Assert.DoesNotContain("/docs/catalog", paths);
        Assert.DoesNotContain("/docs", paths);
    }

    [Fact]
    public async Task DevelopmentOnlyDisabled_MapsCatalogAndPage()
    {
        await using var app = await BuildApp(o => o.DevelopmentOnly = false);

        var paths = RoutePaths(app);
        Assert.Contains("/docs/catalog", paths);
        Assert.Contains("/docs", paths);
    }

    [Fact]
    public async Task Catalog_ListsControllerRouteWithXmlDocs_AndSkipsOwnAndCatchAll()
    {
        await using var app = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.ExtraEndpoints.Add(new ApiDocExtraEndpoint { Method = "WS", Path = "/ws/feed", Group = "realtime" });
        });

        var entries = CatalogEntries(app);
        var widget = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}");

        Assert.Equal("GET", widget.GetProperty("method").GetString());
        Assert.Equal("api/widgets", widget.GetProperty("group").GetString());
        Assert.Equal("unknown", widget.GetProperty("auth").GetString());
        Assert.Equal("Gets a widget.", widget.GetProperty("summary").GetString());
        var ps = widget.GetProperty("parameters");
        Assert.Equal("id", ps[0].GetProperty("name").GetString());
        Assert.True(ps[0].GetProperty("required").GetBoolean());      // path params always required
        Assert.Equal("verbose", ps[1].GetProperty("name").GetString());
        Assert.False(ps[1].GetProperty("required").GetBoolean());     // default value → optional
        Assert.Equal("WidgetDocs", widget.GetProperty("controller").GetString());

        // 目录自身端点与 catch-all 永远不入目录
        Assert.DoesNotContain(entries, e => e.GetProperty("path").GetString() is "/docs" or "/docs/catalog");
        Assert.DoesNotContain(entries, e => e.GetProperty("path").GetString()!.Contains('*'));

        // 手工补充的非 HTTP 条目入目录
        Assert.Contains(entries, e => e.GetProperty("path").GetString() == "/ws/feed"
            && e.GetProperty("group").GetString() == "realtime");
    }

    [Fact]
    public async Task Catalog_OverlayWinsOverDefaults()
    {
        var overlay = Path.Combine(Path.GetTempPath(), $"apidocs-overlay-{Guid.NewGuid():N}.json");
        File.WriteAllText(overlay, """
            { "endpoints": { "GET /api/widgets/{id}": { "group": "widgets", "note": "manual", "auth": "jwt" } } }
            """);
        try
        {
            await using var app = await BuildApp(o =>
            {
                o.DevelopmentOnly = false;
                o.OverlayPath = overlay;
                o.AuthDetector = _ => "permission";
            });

            var entries = CatalogEntries(app);
            var widget = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}");
            Assert.Equal("widgets", widget.GetProperty("group").GetString());
            Assert.Equal("jwt", widget.GetProperty("auth").GetString());
            Assert.Equal("manual", widget.GetProperty("note").GetString());
        }
        finally
        {
            File.Delete(overlay);
        }
    }

    [Fact]
    public async Task Catalog_ComplexQueryAndResponseTypes_ExpandBoundedSchemas()
    {
        await using var app = await BuildApp(o => o.DevelopmentOnly = false);

        var entries = CatalogEntries(app);
        var search = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/search");
        var input = search.GetProperty("parameters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "input");
        var schema = input.GetProperty("schema");
        Assert.Equal("object", schema.GetProperty("kind").GetString());
        Assert.Equal("WidgetSearchInput", schema.GetProperty("type").GetString());
        Assert.Equal("PubSoft.Core.Tests.WidgetSearchInput", schema.GetProperty("clrType").GetString());

        var fields = schema.GetProperty("fields").EnumerateArray().ToList();
        var project = Assert.Single(fields, f => f.GetProperty("name").GetString() == "ProjectId");
        Assert.Equal("primitive", project.GetProperty("kind").GetString());
        Assert.Equal("Int64", project.GetProperty("type").GetString());
        Assert.True(project.GetProperty("nullable").GetBoolean());
        Assert.False(project.GetProperty("required").GetBoolean());
        Assert.Equal("Project id.", project.GetProperty("doc").GetString());

        var pageIndex = Assert.Single(fields, f => f.GetProperty("name").GetString() == "PageIndex");
        Assert.True(pageIndex.GetProperty("required").GetBoolean());
        var status = Assert.Single(fields, f => f.GetProperty("name").GetString() == "Status");
        Assert.Equal("enum", status.GetProperty("kind").GetString());
        Assert.Contains(status.GetProperty("enumValues").EnumerateArray(), v => v.GetString() == "Active");

        var nested = Assert.Single(fields, f => f.GetProperty("name").GetString() == "Nested");
        Assert.Equal("object", nested.GetProperty("kind").GetString());
        var nestedFields = nested.GetProperty("fields").EnumerateArray().ToList();
        Assert.Contains(nestedFields, f => f.GetProperty("name").GetString() == "Label");
        var child = Assert.Single(nestedFields, f => f.GetProperty("name").GetString() == "Child");
        Assert.True(child.GetProperty("truncated").GetBoolean());
        Assert.Equal("depth", child.GetProperty("truncatedReason").GetString());

        var responseSchema = search.GetProperty("responseSchema");
        Assert.Equal("object", responseSchema.GetProperty("kind").GetString());
        Assert.Equal("WidgetSearchResult", responseSchema.GetProperty("type").GetString());
        var responseFields = responseSchema.GetProperty("fields").EnumerateArray().ToList();
        var items = Assert.Single(responseFields, f => f.GetProperty("name").GetString() == "Items");
        Assert.Equal("array", items.GetProperty("kind").GetString());
        var element = items.GetProperty("element");
        Assert.Equal("object", element.GetProperty("kind").GetString());
        Assert.Contains(element.GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "Id");
    }

    [Fact]
    public async Task CatalogEndpoint_SerializesReflectionSchemasOverHttp()
    {
        await using var app = await BuildApp(o => o.DevelopmentOnly = false);
        using var client = app.GetTestClient();

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/docs/catalog", TestContext.Current.CancellationToken));
        var search = doc.RootElement.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("endpoints").EnumerateArray())
            .Single(e => e.GetProperty("path").GetString() == "/api/widgets/search");
        var schema = search.GetProperty("parameters")[0].GetProperty("schema");
        Assert.Equal("object", schema.GetProperty("kind").GetString());
        Assert.Contains(schema.GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "ProjectId");
    }

    [Fact]
    public async Task Catalog_SchemaCyclesAndDisableSwitch_AreHonest()
    {
        await using var app = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.MaxSchemaDepth = 5;
        });
        var entries = CatalogEntries(app);
        var search = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/search");
        var inputSchema = search.GetProperty("parameters")[0].GetProperty("schema");
        var nested = inputSchema.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "Nested");
        var child = nested.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "Child");
        Assert.True(child.GetProperty("truncated").GetBoolean());
        Assert.Equal("cycle", child.GetProperty("truncatedReason").GetString());

        await using var disabled = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.IncludeTypeSchemas = false;
        });
        var disabledSearch = Assert.Single(CatalogEntries(disabled), e => e.GetProperty("path").GetString() == "/api/widgets/search");
        Assert.Equal(JsonValueKind.Null, disabledSearch.GetProperty("responseSchema").ValueKind);
        Assert.Equal(JsonValueKind.Null, disabledSearch.GetProperty("parameters")[0].GetProperty("schema").ValueKind);
    }

    [Fact]
    public async Task Catalog_SchemaPropertyAndNodeBudgets_AreExplicitHardLimits()
    {
        await using var propertyLimited = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.MaxSchemaProperties = 2;
        });
        var inputSchema = Assert.Single(CatalogEntries(propertyLimited), e => e.GetProperty("path").GetString() == "/api/widgets/search")
            .GetProperty("parameters")[0].GetProperty("schema");
        Assert.True(inputSchema.GetProperty("truncated").GetBoolean());
        Assert.Equal("properties", inputSchema.GetProperty("truncatedReason").GetString());
        Assert.Equal(2, inputSchema.GetProperty("fields").GetArrayLength());

        await using var nodeLimited = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.MaxSchemaNodes = 2;
        });
        var nodeSchema = Assert.Single(CatalogEntries(nodeLimited), e => e.GetProperty("path").GetString() == "/api/widgets/search")
            .GetProperty("parameters")[0].GetProperty("schema");
        Assert.True(nodeSchema.GetProperty("truncated").GetBoolean());
        Assert.Equal("budget", nodeSchema.GetProperty("truncatedReason").GetString());
        Assert.True(nodeSchema.GetProperty("fields").GetArrayLength() <= 1);
    }

    [Fact]
    public async Task Catalog_ProducesResponseTypeMetadata_ExpandsIActionResultPayload()
    {
        await using var app = await BuildApp(o => o.DevelopmentOnly = false);

        var operation = Assert.Single(CatalogEntries(app), e => e.GetProperty("path").GetString() == "/api/widgets/operation");
        Assert.Equal("WidgetOperationResult", operation.GetProperty("returns").GetString());
        Assert.Equal("object", operation.GetProperty("responseSchema").GetProperty("kind").GetString());
        Assert.Contains(operation.GetProperty("responseSchema").GetProperty("fields").EnumerateArray(),
            f => f.GetProperty("name").GetString() == "Accepted");

        var actionResult = Assert.Single(CatalogEntries(app), e => e.GetProperty("path").GetString() == "/api/widgets/actionresult");
        Assert.Equal("ActionResult-generic operation.", actionResult.GetProperty("summary").GetString());
        Assert.Equal("WidgetOperationResult", actionResult.GetProperty("returns").GetString());
        Assert.Equal("object", actionResult.GetProperty("responseSchema").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Catalog_GlobalAuthorizeFilterAndAllowAnonymous_AreDetectedAsFacts()
    {
        await using var app = await BuildApp(
            o => o.DevelopmentOnly = false,
            mvc => mvc.Filters.Add(new AuthorizeFilter()));

        var entries = CatalogEntries(app);
        var widget = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}");
        Assert.Equal("jwt", widget.GetProperty("auth").GetString());
        var open = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/open");
        Assert.Equal("open", open.GetProperty("auth").GetString());
    }

    [Fact]
    public async Task Catalog_AuthDetectorCanLabelCustomPermissionFilters()
    {
        await using var app = await BuildApp(o =>
        {
            o.DevelopmentOnly = false;
            o.AuthDetector = ep => ep.Metadata.Any(m => m is RequirePermissionDocsAttribute) ? "permission" : null;
        });

        var entries = CatalogEntries(app);
        var approve = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}/approve");
        Assert.Equal("permission", approve.GetProperty("auth").GetString());
        var rename = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}/rename");
        Assert.Equal("unknown", rename.GetProperty("auth").GetString());
    }

    // EndpointDataSource 只在 host 启动后才物化 app 级端点 —— TestServer 不占端口
    private static async Task<WebApplication> BuildApp(Action<ApiDocsOptions> configure, Action<MvcOptions>? configureMvc = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers(o => configureMvc?.Invoke(o)).AddApplicationPart(typeof(WidgetDocsController).Assembly);
        builder.Services.AddPubSoftApiDocs(configure);
        var app = builder.Build();
        app.MapControllers();
        app.MapFallback(() => "spa");
        app.MapPubSoftApiDocs();
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Catalog_NonGetWithoutAuthMetadata_IsUnknownNotGuessedJwt()
    {
        await using var app = await BuildApp(o => o.DevelopmentOnly = false);

        var entries = CatalogEntries(app);
        var rename = Assert.Single(entries, e => e.GetProperty("path").GetString() == "/api/widgets/{id}/rename");
        Assert.Equal("POST", rename.GetProperty("method").GetString());
        Assert.Equal("unknown", rename.GetProperty("auth").GetString());  // honest: no claim
        var label = rename.GetProperty("parameters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "label");
        Assert.True(label.GetProperty("required").GetBoolean());          // non-nullable string via NRT
    }

    [Fact]
    public async Task MapPubSoftApiDocs_WithoutAdd_ThrowsAtMapTime()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        Assert.Throws<InvalidOperationException>(() => app.MapPubSoftApiDocs());
    }

    private static List<string> RoutePaths(WebApplication app)
        => app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "")
            .ToList();

    private static List<JsonElement> CatalogEntries(WebApplication app)
    {
        var catalog = app.Services.GetRequiredService<ApiDocsCatalogService>().GetCatalog();
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(catalog));
        return doc.RootElement.GetProperty("groups")
            .EnumerateArray()
            .SelectMany(g => g.GetProperty("endpoints").EnumerateArray().Select(e => e.Clone()))
            .ToList();
    }
}

public sealed class WidgetDocsController : ControllerBase
{
    /// <summary>Gets a widget.</summary>
    /// <param name="id">Widget id.</param>
    /// <param name="verbose">Verbose output.</param>
    [HttpGet("api/widgets/{id}")]
    public string GetWidget(long id, bool verbose = false) => "widget";

    /// <summary>Renames a widget.</summary>
    [HttpPost("api/widgets/{id}/rename")]
    public string Rename(long id, string label) => "ok";

    /// <summary>Searches widgets.</summary>
    [HttpGet("api/widgets/search")]
    public WidgetSearchResult Search([FromQuery] WidgetSearchInput input) => new();

    /// <summary>Operation-shaped action whose payload is declared by response metadata.</summary>
    [HttpGet("api/widgets/operation")]
    [ProducesResponseType(typeof(WidgetOperationResult), 200)]
    public IActionResult Operation() => new OkResult();

    /// <summary>ActionResult-generic operation.</summary>
    [HttpGet("api/widgets/actionresult")]
    public ActionResult<WidgetOperationResult> ActionResultOperation() => new WidgetOperationResult();

    /// <summary>Open widget endpoint.</summary>
    [AllowAnonymous]
    [HttpGet("api/widgets/open")]
    public string Open() => "open";

    /// <summary>Approves a widget.</summary>
    [RequirePermissionDocs]
    [HttpPost("api/widgets/{id}/approve")]
    public string Approve(long id) => "ok";
}

public enum WidgetDocsStatus
{
    Active,
    Archived
}

public sealed class WidgetSearchInput
{
    /// <summary>Project id.</summary>
    public long? ProjectId { get; set; }
    public WidgetDocsStatus? Status { get; set; }
    public string? Keyword { get; set; }
    public int PageIndex { get; set; }
    public WidgetSearchNested? Nested { get; set; }
}

public sealed class WidgetSearchNested
{
    public string? Label { get; set; }
    public WidgetSearchNested? Child { get; set; }
}

public sealed class WidgetSearchResult
{
    public List<WidgetResultItem> Items { get; set; } = [];
    public int Total { get; set; }
}

public sealed class WidgetResultItem
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class WidgetOperationResult
{
    public bool Accepted { get; set; }
}

public sealed class RequirePermissionDocsAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        => _ = await next();
}
