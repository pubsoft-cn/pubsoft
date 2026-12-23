using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
var services = new ServiceCollection();
services.AddDbContext<SmokeDbContext>(options => options.UseSqlite(connection));
services.AddSingleton<ITenantContext, SmokeTenantContext>();
services.AddSingleton<PubSoft.Core.IIdGenerator>(new PubSoft.Core.SnowflakeIdGenerator(1));
services.AddPubSoftEfCoreAuditPersistence<SmokeDbContext>();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var context = scope.ServiceProvider.GetRequiredService<SmokeDbContext>();
await context.Database.EnsureCreatedAsync();
var sink = scope.ServiceProvider.GetRequiredService<IAuditSnapshotSink>();
if (sink is not EfCoreAuditSnapshotSink<SmokeDbContext>)
    throw new InvalidOperationException("Audit EF sink registration check failed.");
var snapshot = new AuditRequestSnapshot(
    new AuditRequestContext(DateTimeOffset.Parse("2026-09-30T12:00:00Z"), "POST", "/payments"),
    new AuditBusinessContext("payments", "transfer", "Account", "account-7"),
    true,
    200,
    null,
    TimeSpan.FromMilliseconds(12),
    Array.Empty<AuditEntityChange>());
await sink.WriteAsync(snapshot);
var stored = await context.Set<AuditLogRecord>().SingleAsync();
if (stored.RequestPath != "/payments" || stored.TenantId != 42)
    throw new InvalidOperationException("Audit EF persistence consumer check failed.");
Console.WriteLine("Isolated PubSoft.Auditing.EntityFrameworkCore consumer persistence check passed.");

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
