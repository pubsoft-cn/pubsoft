using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using PubSoft.AspNetCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class DevSurfaceGuardTests
{
    // ── core scan logic ──

    [Fact]
    public void Scan_NoDevEndpoints_SilentPass()
    {
        using var app = BuildApp("Production");
        app.MapPost("/api/items", () => "x");

        Assert.Empty(DevSurfaceGuard.FindDevSurfaceEndpoints(DataSources(app)));
    }

    [Fact]
    public void Scan_MatchesExactDevRoot_AndChildren()
    {
        using var app = BuildApp("Production");
        app.MapPost("/dev", () => "x");
        app.MapPost("/dev/token", () => "x");

        var hits = DevSurfaceGuard.FindDevSurfaceEndpoints(DataSources(app));

        Assert.Contains("/dev", hits);
        Assert.Contains("/dev/token", hits);
    }

    [Fact]
    public void Scan_DoesNotMatchPrefixLookalikes()
    {
        using var app = BuildApp("Production");
        app.MapPost("/devx/thing", () => "x");
        app.MapPost("/api/dev-status", () => "x");

        Assert.Empty(DevSurfaceGuard.FindDevSurfaceEndpoints(DataSources(app)));
    }

    [Fact]
    public void Scan_CaseInsensitive()
    {
        using var app = BuildApp("Production");
        app.MapPost("/DEV/token", () => "x");

        Assert.NotEmpty(DevSurfaceGuard.FindDevSurfaceEndpoints(DataSources(app)));
    }

    // ── verdict ladder ──

    [Fact]
    public void Production_HandRolledDevEndpoint_ThrowsWithRouteNames()
    {
        using var app = BuildApp("Production");
        app.MapPost("/dev/token", () => "x");
        app.MapGet("/dev/probe", () => "x");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DevSurfaceGuard.Enforce(DataSources(app), app.Environment, app.Configuration));
        Assert.Contains("/dev/token", ex.Message);
        Assert.Contains("/dev/probe", ex.Message);
    }

    [Fact]
    public void Development_DevEndpoint_Passes()
    {
        using var app = BuildApp("Development");
        app.MapPost("/dev/token", () => "x");

        DevSurfaceGuard.Enforce(DataSources(app), app.Environment, app.Configuration);
    }

    [Fact]
    public void Production_DevEndpointWithOptIn_Passes()
    {
        using var app = BuildApp("Production", optIn: true);
        app.MapPost("/dev/token", () => "x");

        DevSurfaceGuard.Enforce(DataSources(app), app.Environment, app.Configuration);
    }

    [Fact]
    public void Production_HelperMappedDevEndpoint_NotPresentSoPasses()
    {
        // MapDevelopmentOnly* 的结构缺席与守卫互为表里: helper 不映射, 扫描自然零命中
        using var app = BuildApp("Production");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");

        DevSurfaceGuard.Enforce(DataSources(app), app.Environment, app.Configuration);
    }

    // ── 显式接线端到端(BinaryIntegrityProbe 同款传播形态) ──

    [Fact]
    public void ExplicitWiring_ProductionHandRolledDevEndpoint_Throws()
    {
        using var app = BuildApp("Production");
        app.MapPost("/dev/token", () => "x");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DevSurfaceGuard.Enforce((IEndpointRouteBuilder)app, app.Environment, app.Configuration));
        Assert.Contains("/dev/token", ex.Message);
    }

    [Fact]
    public void ExplicitWiring_DevelopmentHelperMapped_Passes()
    {
        using var app = BuildApp("Development");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");

        DevSurfaceGuard.Enforce((IEndpointRouteBuilder)app, app.Environment, app.Configuration);
    }

    [Fact]
    public void ExplicitWiring_CleanProduction_Passes()
    {
        using var app = BuildApp("Production");
        app.MapPost("/api/items", () => "x");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");   // 结构性缺席

        DevSurfaceGuard.Enforce((IEndpointRouteBuilder)app, app.Environment, app.Configuration);
    }

    private static WebApplication BuildApp(string environment, bool optIn = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");   // 不占用固定端口
        if (optIn)
            builder.Configuration[DevelopmentOnlyEndpointRouteBuilderExtensions.EnabledConfigurationKey] = "true";
        return builder.Build();
    }

    private static IEnumerable<EndpointDataSource> DataSources(WebApplication app)
        => ((IEndpointRouteBuilder)app).DataSources;
}
