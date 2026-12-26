using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Caching;
using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.EntityFrameworkCore;
using PubSoft.Core;

await using var connection = new SqliteConnection("Data Source=ccsmoke;Mode=Memory;Cache=Shared");
await connection.OpenAsync();

var services = new ServiceCollection();
services.AddLogging();
services.AddDbContext<SmokeDbContext>(options => options.UseSqlite(connection));
services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(1));
services.AddPubSoftMemoryCache();
services.AddPubSoftClientCapabilities();
services.AddPubSoftEfCoreClientCapabilityStore<SmokeDbContext>();
var provider = services.BuildServiceProvider();

await using (var scope = provider.CreateAsyncScope())
{
    var context = scope.ServiceProvider.GetRequiredService<SmokeDbContext>();
    await context.Database.EnsureCreatedAsync();
}

var store = provider.GetRequiredService<IClientCapabilityGrantStore>();

// roundtrip through the packed artifact: write, read, evaluate
await store.UpsertAsync(new ClientCapabilityGrant
{
    ClientCode = "orders",
    IsEnabled = true,
    Actions = ["wallet.consume"],
    Dimensions = new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42"] },
    Remark = "smoke",
});
var read = await store.GetAsync("orders");
if (read is null || read.Actions is not ["wallet.consume"] || read.Dimensions?["merchant"] is not ["42"])
    throw new InvalidOperationException("Grant roundtrip through EF store failed.");

var evaluator = provider.GetRequiredService<IClientCapabilityEvaluator>();
var allowed = await evaluator.CheckAsync("orders", "wallet.consume", new Dictionary<string, string?> { ["merchant"] = "42" });
if (!allowed.IsAllowed)
    throw new InvalidOperationException("Evaluator over EF store must admit the granted shape.");
var denied = await evaluator.CheckAsync("orders", "wallet.refund");
if (denied.IsAllowed)
    throw new InvalidOperationException("Evaluator over EF store must deny unlisted actions.");

// write-path invalidation: seed the cache, mutate, the stale entry must be gone
var cache = provider.GetRequiredService<ICache>();
var key = ClientCapabilityCacheKeys.For("pubsoft:client-capabilities:", "orders");
await cache.SetAsync(key, new object(), TimeSpan.FromMinutes(10));
await store.UpsertAsync(read with { IsEnabled = false });
if (await cache.ExistsAsync(key))
    throw new InvalidOperationException("Write-path cache invalidation missing.");
var afterDisable = await store.GetAsync("orders");
if (afterDisable is null || afterDisable.IsEnabled)
    throw new InvalidOperationException("Disable mutation did not persist.");

// write-time validation refuses malformed grants
var rejected = false;
try
{
    await store.UpsertAsync(new ClientCapabilityGrant { ClientCode = "", Actions = [] });
}
catch (ArgumentException)
{
    rejected = true;
}
if (!rejected)
    throw new InvalidOperationException("Write-time validation must reject malformed grants.");

await provider.DisposeAsync();
Console.WriteLine("PubSoft.ClientCapabilities.EntityFrameworkCore consumer smoke passed.");

internal sealed class SmokeDbContext(DbContextOptions<SmokeDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.ConfigurePubSoftClientCapabilityState();
}
