using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;

await using var connection = new SqliteConnection("Data Source=auditsmoke;Mode=Memory;Cache=Shared");
await connection.OpenAsync();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<SmokeDbContext>(options => options.UseSqlite(connection));
builder.Services.AddSingleton<ITenantContext, SmokeTenantContext>();
builder.Services.AddPubSoftAuditQuery<SmokeDbContext>();
builder.WebHost.UseUrls("http://127.0.0.1:0");
var app = builder.Build();
app.MapPubSoftAuditLogs<SmokeDbContext>("/audit-logs");
app.MapPubSoftAuditLogs<SmokeDbContext>("/secure/audit-logs")
    .RequireAuthorization();
await app.StartAsync();

await using (var scope = app.Services.CreateAsyncScope())
{
    var context = scope.ServiceProvider.GetRequiredService<SmokeDbContext>();
    await context.Database.EnsureCreatedAsync();
    context.Set<AuditLogRecord>().Add(new AuditLogRecord
    {
        Id = 42001,
        HttpMethod = "GET",
        RequestPath = "/smoke",
        Success = true,
        StatusCode = 200,
        Detail = "sensitive-payload",
        StartedAt = DateTimeOffset.UtcNow,
    });
    await context.SaveChangesAsync();
}

// RequireAuthorization metadata fanned out to both endpoints of the secured mapping -
// the composite convention check
var securedCount = app.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>()
    .SelectMany(ds => ds.Endpoints)
    .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
    .Count(e => e.RoutePattern.RawText?.Contains("secure/audit-logs", StringComparison.Ordinal) == true
        && e.Metadata.Any(m => m is Microsoft.AspNetCore.Authorization.IAuthorizeData));
if (securedCount != 2)
    throw new InvalidOperationException($"Expected authorization metadata on both secured endpoints, found {securedCount}.");

using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
// full HTTP roundtrip: tenant-42 rows visible in scope, sensitive payloads suppressed by default
using var listResponse = await client.GetAsync("/audit-logs");
if (listResponse.StatusCode != System.Net.HttpStatusCode.OK)
    throw new InvalidOperationException($"List endpoint answered {(int)listResponse.StatusCode}.");
var listBody = await listResponse.Content.ReadAsStringAsync();
if (!listBody.Contains("\"requestPath\":\"/smoke\"", StringComparison.Ordinal)
    || listBody.Contains("sensitive-payload", StringComparison.Ordinal))
    throw new InvalidOperationException($"Wire shape or suppression wrong: {listBody}");
if (!string.Equals(listResponse.Headers.CacheControl?.ToString(), "no-store", StringComparison.Ordinal))
    throw new InvalidOperationException("Cache-Control: no-store missing.");
using var detailResponse = await client.GetAsync("/audit-logs/42001");
if (detailResponse.StatusCode != System.Net.HttpStatusCode.OK)
    throw new InvalidOperationException($"Detail endpoint answered {(int)detailResponse.StatusCode}.");

// fail-closed assembly: mapping without the read-side registration must throw at map time
var unmapped = WebApplication.CreateBuilder(args);
unmapped.Services.AddDbContext<SmokeDbContext>(options => options.UseSqlite(connection));
unmapped.Services.AddSingleton<ITenantContext, SmokeTenantContext>();
var unmappedApp = unmapped.Build();
var threw = false;
try
{
    unmappedApp.MapPubSoftAuditLogs<SmokeDbContext>("/audit-logs");
}
catch (InvalidOperationException)
{
    threw = true;
}

if (!threw)
    throw new InvalidOperationException("MapPubSoftAuditLogs without AddPubSoftAuditQuery did not fail at map time.");

await app.StopAsync();
await unmappedApp.DisposeAsync();
await app.DisposeAsync();
Console.WriteLine("Isolated PubSoft.Auditing.AspNetCore consumer endpoint check passed.");

sealed class SmokeDbContext(DbContextOptions<SmokeDbContext> options, ITenantContext tenantContext)
    : PubSoftDbContext(options, tenantContext)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ConfigurePubSoftAuditPersistence();
    }
}

sealed class SmokeTenantContext : ITenantContext
{
    public long? TenantId => 42;
}
