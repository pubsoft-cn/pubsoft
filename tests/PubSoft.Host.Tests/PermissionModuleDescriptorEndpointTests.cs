using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Authorization;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class PermissionModuleDescriptorEndpointTests
{

    private static async Task<(WebApplication Host, HttpClient Client)> StartAsync(
        Action<PermissionModuleDescriptorEndpointOptions>? configure = null,
        bool registerDiscovery = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(DescriptorProbeController).Assembly);
        if (registerDiscovery)
            builder.Services.AddPermissionModuleDiscovery();
        var app = builder.Build();
        app.MapControllers();
        if (registerDiscovery)
        {
            app.MapPubSoftPermissionModuleDescriptor(
                "/api/permission-modules/descriptor",
                configure ?? (o => o.ServiceName = "demo-app"));
        }

        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient());
    }

    [Fact]
    public async Task DescriptorDocumentCarriesTheCanonicalWireShape()
    {
        var (host, client) = await StartAsync();
        using (host)
        {
            var response = await client.GetAsync("/api/permission-modules/descriptor", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            var root = json.RootElement;
            Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
            Assert.Equal("demo-app", root.GetProperty("service").GetString());
            Assert.True(root.TryGetProperty("generatedAt", out _));
            Assert.Equal(JsonValueKind.Array, root.GetProperty("modules").ValueKind);

            var modules = root.GetProperty("modules").EnumerateArray().ToList();
            Assert.Equal(2, modules.Count);
            foreach (var module in modules)
            {
                Assert.True(module.TryGetProperty("moduleKey", out _));
                Assert.True(module.TryGetProperty("clientCode", out _));
                Assert.True(module.TryGetProperty("availableFlags", out _));
                Assert.Equal(JsonValueKind.Array, module.GetProperty("customPermissions").ValueKind);
                Assert.Equal(JsonValueKind.Array, module.GetProperty("apiPaths").ValueKind);
            }
        }
    }

    [Fact]
    public async Task EmptyClientCodesResolveToTheServiceNameOnTheWire()
    {
        var (host, client) = await StartAsync();
        using (host)
        {
            using var json = JsonDocument.Parse(
                await client.GetStringAsync("/api/permission-modules/descriptor", TestContext.Current.CancellationToken));

            var modules = json.RootElement.GetProperty("modules").EnumerateArray().ToList();
            var alpha = modules.Single(module => module.GetProperty("moduleKey").GetString() == "probe_alpha");
            var beta = modules.Single(module => module.GetProperty("moduleKey").GetString() == "probe_beta");
            Assert.Equal("demo-app", alpha.GetProperty("clientCode").GetString());
            Assert.Equal("other-client", beta.GetProperty("clientCode").GetString());
            Assert.Equal("export", beta.GetProperty("customPermissions")[0].GetString());
        }
    }

    [Fact]
    public async Task DocumentHashVerifiesAgainstItsOwnContent()
    {
        var (host, client) = await StartAsync();
        using (host)
        {
            var body = await client.GetStringAsync("/api/permission-modules/descriptor", TestContext.Current.CancellationToken);
            var document = JsonSerializer.Deserialize<PermissionModuleDescriptorDocument>(
                body, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            Assert.NotNull(document);
            Assert.True(PermissionModuleDescriptorCanonicalizer.VerifyContentHash(document));
        }
    }

    [Fact]
    public async Task RepeatedExportsProduceAnIdenticalContentHash()
    {
        var (host, client) = await StartAsync();
        using (host)
        {
            var first = JsonDocument.Parse(await client.GetStringAsync("/api/permission-modules/descriptor", TestContext.Current.CancellationToken));
            var second = JsonDocument.Parse(await client.GetStringAsync("/api/permission-modules/descriptor", TestContext.Current.CancellationToken));

            Assert.Equal(
                first.RootElement.GetProperty("contentHash").GetString(),
                second.RootElement.GetProperty("contentHash").GetString());
        }
    }

    [Fact]
    public async Task MissingServiceNameFailsAtMapTime()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers();
        builder.Services.AddPermissionModuleDiscovery();
        await using var app = builder.Build();

        var ex = Assert.Throws<InvalidOperationException>(
            () => app.MapPubSoftPermissionModuleDescriptor("/api/permission-modules/descriptor"));

        Assert.Contains("ServiceName", ex.Message);
    }

    [Fact]
    public async Task MappingWithoutDiscoveryFailsAtMapTime()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers();
        await using var app = builder.Build();

        var ex = Assert.Throws<InvalidOperationException>(
            () => app.MapPubSoftPermissionModuleDescriptor(
                "/api/permission-modules/descriptor",
                o => o.ServiceName = "demo-app"));

        Assert.Contains("AddPermissionModuleDiscovery", ex.Message);
    }

    [Fact]
    public async Task AuthorizationConventionsAttachToTheEndpoint()
    {
        // endpoint metadata materializes after start
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(DescriptorProbeController).Assembly);
        builder.Services.AddPermissionModuleDiscovery();
        var app = builder.Build();
        app.MapControllers();
        app.MapPubSoftPermissionModuleDescriptor(
            "/api/permission-modules/descriptor",
            o => o.ServiceName = "demo-app").RequireAuthorization("probe-policy");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using (app)
        {
            var dataSources = app.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>();
            var endpoint = dataSources.SelectMany(ds => ds.Endpoints)
                .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/api/permission-modules/descriptor");

            var authorize = Assert.Single(endpoint.Metadata.OfType<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
            Assert.Equal("probe-policy", authorize.Policy);
        }
    }
}

[ApiController]
[Route("api/probe/items")]
public sealed class DescriptorProbeController : ControllerBase
{
    [HttpGet]
    [RequirePermission("probe_alpha", PermissionFlags.Query)]
    public string Get() => "ok";

    [HttpPost]
    [RequirePermission("probe_beta", PermissionFlags.Modify, "other-client")]
    [RequireCustomPermission("probe_beta", "export", "other-client")]
    public string Post() => "ok";
}
