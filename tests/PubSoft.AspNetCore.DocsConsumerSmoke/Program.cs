using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.AspNetCore.Docs;

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddControllers();
builder.Services.AddPubSoftApiDocs(options =>
{
    // smoke runs under the default Production environment — exercise the explicit opt-in
    options.DevelopmentOnly = false;
    // public extension point: hosts map their own permission filters onto honest auth labels
    options.AuthDetector = _ => null;
});
await using var app = builder.Build();
app.MapControllers();
app.MapPubSoftApiDocs();
// app-level endpoints materialize into EndpointDataSource only once the host starts
await app.StartAsync();

var endpoints = app.Services.GetRequiredService<EndpointDataSource>()
    .Endpoints.OfType<RouteEndpoint>().ToList();
if (endpoints.All(e => e.RoutePattern.RawText != "/docs/catalog") ||
    endpoints.All(e => e.RoutePattern.RawText != "/docs"))
    throw new InvalidOperationException("Docs endpoints were not mapped.");

var catalog = app.Services.GetRequiredService<ApiDocsCatalogService>().GetCatalog();
var json = JsonSerializer.Serialize(catalog);
using var doc = JsonDocument.Parse(json);
var entries = doc.RootElement.GetProperty("groups")
    .EnumerateArray()
    .SelectMany(g => g.GetProperty("endpoints").EnumerateArray().Select(e => e.Clone()))
    .ToList();
var listed = entries.Select(e => e.GetProperty("path").GetString()).ToList();
if (!listed.Contains("/api/widgets/{id}"))
    throw new InvalidOperationException("Controller route missing from docs catalog.");
if (listed.Any(p => p is "/docs" or "/docs/catalog"))
    throw new InvalidOperationException("Docs catalog lists its own endpoints.");

var search = entries.SingleOrDefault(e => e.GetProperty("path").GetString() == "/api/widgets/search");
if (search.ValueKind == JsonValueKind.Undefined)
    throw new InvalidOperationException("Complex input route missing from docs catalog.");
var inputSchema = search.GetProperty("parameters").EnumerateArray()
    .Single(p => p.GetProperty("name").GetString() == "input").GetProperty("schema");
if (inputSchema.GetProperty("kind").GetString() != "object"
    || !inputSchema.GetProperty("fields").EnumerateArray().Any(f => f.GetProperty("name").GetString() == "Keyword"))
    throw new InvalidOperationException("Docs catalog did not expand the complex query input schema.");
if (search.GetProperty("responseSchema").GetProperty("kind").GetString() != "object")
    throw new InvalidOperationException("Docs catalog did not emit a response schema.");

Console.WriteLine("Isolated PubSoft.AspNetCore.Docs consumer smoke check passed.");

public sealed class SmokeWidgetController : ControllerBase
{
    /// <summary>Gets a widget.</summary>
    [HttpGet("api/widgets/{id}")]
    public string GetWidget(long id) => "widget";

    /// <summary>Searches widgets.</summary>
    [HttpGet("api/widgets/search")]
    public SmokeWidgetSearchResult Search([FromQuery] SmokeWidgetSearchInput input) => new();
}

public sealed class SmokeWidgetSearchInput
{
    public string? Keyword { get; set; }
}

public sealed class SmokeWidgetSearchResult
{
    public int Total { get; set; }
}
