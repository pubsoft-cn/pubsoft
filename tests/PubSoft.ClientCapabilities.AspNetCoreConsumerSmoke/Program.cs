using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddLogging();
builder.Services.AddPubSoftMemoryCache();
builder.Services.AddSingleton<IClientCapabilityGrantStore>(new SmokeStore());
builder.Services.AddPubSoftClientCapabilities();
builder.Services.AddPubSoftClientCapabilityEnforcement();
builder.Services.AddAuthentication("Smoke")
    .AddScheme<AuthenticationSchemeOptions, SmokeAuthHandler>("Smoke", _ => { });
builder.Services.AddAuthorization();
builder.WebHost.UseUrls("http://127.0.0.1:0");
var app = builder.Build();
app.UseAuthentication();
app.MapGet("/consume", () => Results.Ok("consumed")).RequireClientCapability("wallet.consume");
await app.StartAsync();

// action metadata published for control-plane discovery
var endpoint = app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
    .SelectMany(ds => ds.Endpoints)
    .OfType<RouteEndpoint>()
    .First(e => e.RoutePattern.RawText == "/consume");
if (endpoint.Metadata.GetMetadata<ClientCapabilityActionMetadata>()?.Action != "wallet.consume")
    throw new InvalidOperationException("Capability action metadata missing from endpoint.");

using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

// granted machine caller passes
using var granted = new HttpRequestMessage(HttpMethod.Get, "/consume");
granted.Headers.Add("x-smoke-claims", "cid=orders");
using var grantedResponse = await client.SendAsync(granted);
if (grantedResponse.StatusCode != System.Net.HttpStatusCode.OK)
    throw new InvalidOperationException($"Granted caller answered {(int)grantedResponse.StatusCode}.");

// unregistered caller denied with correlation but no reconnaissance detail
using var denied = new HttpRequestMessage(HttpMethod.Get, "/consume");
denied.Headers.Add("x-smoke-claims", "cid=ghost");
using var deniedResponse = await client.SendAsync(denied);
if (deniedResponse.StatusCode != System.Net.HttpStatusCode.Forbidden)
    throw new InvalidOperationException($"Unregistered caller answered {(int)deniedResponse.StatusCode}.");
var body = await deniedResponse.Content.ReadAsStringAsync();
if (!body.Contains("wallet.consume", StringComparison.Ordinal) || body.Contains("no capability grant", StringComparison.Ordinal))
    throw new InvalidOperationException($"Denial wire shape wrong: {body}");

// unauthenticated denied
using var anonymousResponse = await client.GetAsync("/consume");
if (anonymousResponse.StatusCode != System.Net.HttpStatusCode.Forbidden)
    throw new InvalidOperationException($"Unauthenticated answered {(int)anonymousResponse.StatusCode}.");

// MachineOnly validation rejects incomplete marker configuration at startup
var invalid = WebApplication.CreateBuilder(args);
invalid.Services.AddPubSoftClientCapabilityEnforcement(options =>
{
    options.Posture = ClientCapabilityEnforcementPosture.MachineOnly;
});
var invalidApp = invalid.Build();
var validationFailed = false;
try
{
    await invalidApp.StartAsync();
}
catch (Exception)
{
    validationFailed = true;
}
if (!validationFailed)
    throw new InvalidOperationException("MachineOnly without marker configuration must fail startup validation.");
await invalidApp.DisposeAsync();

await app.DisposeAsync();
Console.WriteLine("PubSoft.ClientCapabilities.AspNetCore consumer smoke passed.");

internal sealed class SmokeStore : IClientCapabilityGrantStore
{
    public Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default)
        => Task.FromResult(clientCode == "orders"
            ? new ClientCapabilityGrant { ClientCode = "orders", IsEnabled = true, Actions = ["wallet.consume"] }
            : null);
    public Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class SmokeAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("x-smoke-claims", out var header) || string.IsNullOrWhiteSpace(header))
            return Task.FromResult(AuthenticateResult.NoResult());
        var claims = header.ToString().Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new Claim(parts[0], parts[1]));
        var identity = new ClaimsIdentity(claims, "Smoke");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Smoke")));
    }
}
