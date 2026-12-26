using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.AspNetCore;
using Xunit;

namespace PubSoft.Security.Tests;

/// <summary>
/// End-to-end enforcement evidence over TestServer: the MVC filter and the minimal-API endpoint
/// filter share one gate, so the matrix is asserted once per surface and the posture matrix once
/// against either. Authentication is header-driven test authentication - the gate consumes
/// ClaimsPrincipal shape, which is exactly what this harness controls; the JWT side of principal
/// construction is covered by the dual-wave suite.
/// </summary>
public sealed class ClientCapabilityEnforcementTests
{
    private sealed class ProbeStore : IClientCapabilityGrantStore
    {
        public readonly Dictionary<string, ClientCapabilityGrant> Grants = new(StringComparer.Ordinal);

        public Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default)
            => Task.FromResult(Grants.TryGetValue(clientCode, out var grant) ? grant : null);

        public Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default)
        {
            Grants[grant.ClientCode] = grant;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default)
        {
            Grants.Remove(clientCode);
            return Task.CompletedTask;
        }
    }

    private static async Task<IHost> StartAppAsync(
        ProbeStore store,
        Action<ClientCapabilityEnforcementOptions>? configureEnforcement = null)
    {
        var builder = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddControllers().AddApplicationPart(typeof(CapabilityProbeController).Assembly);
                    services.AddAuthentication("Probe")
                        .AddScheme<AuthenticationSchemeOptions, HeaderProbeAuthHandler>("Probe", _ => { });
                    services.AddAuthorization();
                    services.AddPubSoftMemoryCache();
                    services.AddSingleton<IClientCapabilityGrantStore>(store);
                    services.AddPubSoftClientCapabilities();
                    services.AddPubSoftClientCapabilityEnforcement(configureEnforcement);
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapControllers();
                        endpoints.MapGet("/minimal-consume", () => Results.Ok("consumed"))
                            .RequireClientCapability("wallet.consume");
                    });
                });
            });
        var host = await builder.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private static HttpClient ClientFor(IHost host, params (string Type, string Value)[] claims)
    {
        var client = host.GetTestClient();
        if (claims.Length > 0)
            client.DefaultRequestHeaders.Add("x-probe-claims", string.Join('|', claims.Select(c => $"{c.Type}={c.Value}")));
        return client;
    }

    private static ClientCapabilityGrant MachineGrant(params string[] actions) => new()
    {
        ClientCode = "orders",
        IsEnabled = true,
        Actions = actions,
    };

    // ── minimal-API surface ──

    [Fact]
    public async Task MinimalApiAdmitsGrantedMachineCaller()
    {
        var store = new ProbeStore();
        await store.UpsertAsync(MachineGrant("wallet.consume"), TestContext.Current.CancellationToken);
        using var host = await StartAppAsync(store);
        using var client = ClientFor(host, ("cid", "orders"));

        using var response = await client.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task MinimalApiDeniesUnregisteredCaller()
    {
        using var host = await StartAppAsync(new ProbeStore());
        using var client = ClientFor(host, ("cid", "ghost"));

        using var response = await client.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task MinimalApiDeniesUnlistedAction()
    {
        var store = new ProbeStore();
        await store.UpsertAsync(MachineGrant("wallet.query"), TestContext.Current.CancellationToken); // consume is not in the list
        using var host = await StartAppAsync(store);
        using var client = ClientFor(host, ("cid", "orders"));

        using var response = await client.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        // the wire correlates the denial without handing a reconnaissance map to the caller
        Assert.Contains("wallet.consume", body);
        Assert.DoesNotContain("no capability grant", body);
    }

    [Fact]
    public async Task MinimalApiPublishesActionMetadata()
    {
        using var host = await StartAppAsync(new ProbeStore());
        var dataSource = host.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>();
        var endpoint = dataSource.Endpoints.First(e => e.DisplayName?.Contains("minimal-consume") == true || e is RouteEndpoint re && re.RoutePattern.RawText == "/minimal-consume");
        var metadata = endpoint.Metadata.GetMetadata<ClientCapabilityActionMetadata>();
        Assert.NotNull(metadata);
        Assert.Equal("wallet.consume", metadata!.Action);
    }

    // ── MVC surface ──

    [Fact]
    public async Task MvcAdmitsGrantedCaller()
    {
        var store = new ProbeStore();
        await store.UpsertAsync(MachineGrant("wallet.refund"), TestContext.Current.CancellationToken);
        using var host = await StartAppAsync(store);
        using var client = ClientFor(host, ("cid", "orders"));

        using var response = await client.PostAsync("/probe-capability/refund", content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task MvcDeniesUnregisteredCaller()
    {
        using var host = await StartAppAsync(new ProbeStore());
        using var client = ClientFor(host, ("cid", "ghost"));

        using var response = await client.PostAsync("/probe-capability/refund", content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ── posture matrix (asserted once - both surfaces share the gate) ──

    [Fact]
    public async Task UnauthenticatedRequestDeniesInEveryPosture()
    {
        using var host = await StartAppAsync(new ProbeStore());
        using var client = host.GetTestClient(); // no claims header at all

        using var response = await client.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task MissingClientClaimDeniesUnderDefaultPosture()
    {
        using var host = await StartAppAsync(new ProbeStore());
        using var client = ClientFor(host, ("sub", "42")); // authenticated, but no cid

        using var response = await client.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task MachineOnlyBypassesUserTrackButGatesMachines()
    {
        var store = new ProbeStore();
        await store.UpsertAsync(MachineGrant("wallet.consume"), TestContext.Current.CancellationToken);
        using var host = await StartAppAsync(store, options =>
        {
            options.Posture = ClientCapabilityEnforcementPosture.MachineOnly;
            options.CallerTypeClaimType = "caller_type";
            options.MachineCallerTypeValue = "Machine";
        });

        // user track: authenticated user without machine marker passes untouched - user-level
        // authorization is an orthogonal track the matrix deliberately does not model
        using var userClient = ClientFor(host, ("caller_type", "User"), ("sub", "42"));
        using var userResponse = await userClient.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, userResponse.StatusCode);

        // machine track: gated by the matrix
        using var machineClient = ClientFor(host, ("caller_type", "Machine"), ("cid", "orders"));
        using var machineResponse = await machineClient.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, machineResponse.StatusCode);

        using var ghostClient = ClientFor(host, ("caller_type", "Machine"), ("cid", "ghost"));
        using var ghostResponse = await ghostClient.GetAsync("/minimal-consume", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, ghostResponse.StatusCode);
    }

    [Fact]
    public void MachineOnlyWithoutMarkerConfigurationFailsValidation()
    {
        var options = new ClientCapabilityEnforcementOptions { Posture = ClientCapabilityEnforcementPosture.MachineOnly };
        var result = new ClientCapabilityEnforcementOptionsValidation().Validate(null, options);
        Assert.True(result.Failed);
    }

    [Fact]
    public void DefaultPosturePassesValidation()
    {
        var result = new ClientCapabilityEnforcementOptionsValidation().Validate(null, new ClientCapabilityEnforcementOptions());
        Assert.False(result.Failed);
    }

    [Fact]
    public void EmptyClientClaimTypeFailsValidation()
    {
        var result = new ClientCapabilityEnforcementOptionsValidation().Validate(null,
            new ClientCapabilityEnforcementOptions { ClientCodeClaimType = "" });
        Assert.True(result.Failed);
    }

    private sealed class HeaderProbeAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("x-probe-claims", out var header) || string.IsNullOrWhiteSpace(header))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = header.ToString().Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .Select(parts => new Claim(parts[0], parts[1]));
            var identity = new ClaimsIdentity(claims, "Probe");
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), "Probe")));
        }
    }
}

/// <summary>Probe controller for the MVC enforcement surface. Must be public and top-level: MVC application-part discovery does not pick up private nested controllers.</summary>
[ApiController]
[Route("probe-capability")]
public sealed class CapabilityProbeController : ControllerBase
{
    [HttpPost("refund")]
    [RequireClientCapability("wallet.refund")]
    public IActionResult Refund() => Ok("refunded");
}
