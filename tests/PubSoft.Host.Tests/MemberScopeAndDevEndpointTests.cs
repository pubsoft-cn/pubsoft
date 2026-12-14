using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PubSoft.AspNetCore;
using PubSoft.Domain;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class MemberScopeAndDevEndpointTests
{
    // ── UsePubSoftMemberScope ──

    [Fact]
    public async Task MemberScope_BoundFromSubClaimInsidePipeline()
    {
        var ambient = new AmbientMemberScopeContext();
        long? observed = null;
        var middleware = new MemberScopeMiddleware(ctx =>
        {
            observed = ambient.MemberId;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "42")], "test"));

        await middleware.InvokeAsync(context, ambient);

        Assert.Equal(42L, observed);
        Assert.Null(ambient.MemberId);   // scope reverts after the pipeline
    }

    [Fact]
    public async Task MemberScope_CustomClaimType()
    {
        var ambient = new AmbientMemberScopeContext();
        long? observed = null;
        var middleware = new MemberScopeMiddleware(ctx =>
        {
            observed = ambient.MemberId;
            return Task.CompletedTask;
        }, claimType: "member");
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "42"), new Claim("member", "7")], "test"));

        await middleware.InvokeAsync(context, ambient);

        Assert.Equal(7L, observed);
    }

    [Fact]
    public async Task MemberScope_UnauthenticatedOrUnparseablePassesThroughWithoutScope()
    {
        var ambient = new AmbientMemberScopeContext();
        long? observed = -1;
        var middleware = new MemberScopeMiddleware(ctx =>
        {
            observed = ambient.MemberId;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(new DefaultHttpContext(), ambient);

        Assert.Null(observed);   // no claim → scope never bound, never leaked
    }

    // ── MapDevelopmentOnly* ──

    [Fact]
    public void DevEndpoint_NotMappedInProduction()
    {
        using var app = BuildApp("Production");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");

        Assert.DoesNotContain(RoutePatterns(app), p => p.Contains("/dev/token"));
    }

    [Fact]
    public void DevEndpoint_MappedInDevelopment()
    {
        using var app = BuildApp("Development");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");

        Assert.Contains(RoutePatterns(app), p => p.Contains("/dev/token"));
    }

    [Fact]
    public void DevEndpoint_MappedInProductionWithExplicitOptIn()
    {
        using var app = BuildApp("Production", optIn: true);
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyPost("/dev/token", () => "x");

        Assert.Contains(RoutePatterns(app), p => p.Contains("/dev/token"));
    }

    [Fact]
    public void DevEndpoint_NormalEndpointsUnaffectedInProduction()
    {
        using var app = BuildApp("Production");
        app.MapPost("/api/items", () => "x");
        ((IEndpointRouteBuilder)app).MapDevelopmentOnlyGet("/dev/probe", () => "x");

        Assert.Contains(RoutePatterns(app), p => p.Contains("/api/items"));
        Assert.DoesNotContain(RoutePatterns(app), p => p.Contains("/dev/probe"));
    }

    private static WebApplication BuildApp(string environment, bool optIn = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        if (optIn)
            builder.Configuration[DevelopmentOnlyEndpointRouteBuilderExtensions.EnabledConfigurationKey] = "true";
        return builder.Build();
    }

    private static IEnumerable<string> RoutePatterns(WebApplication app)
        => ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "");
}
