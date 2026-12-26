using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Authorization;
using PubSoft.Core;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Security;
using PubSoft.Security.EntityFrameworkCore;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();

var services = new ServiceCollection();
services.AddDbContext<SmokeDbContext>(options => options.UseSqlite(connection));
services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(1));
services.AddPubSoftEfCoreRefreshTokenFamilyStore<SmokeDbContext>();
services.AddPubSoftEfCoreTokenDenylist<SmokeDbContext>();
services.AddPubSoftEfCoreSubjectRevocationEpochStore<SmokeDbContext>();
services.AddPubSoftEfCorePermissionGrantProvider<SmokeDbContext>();
services.AddPubSoftEfCorePermissionGrantManager<SmokeDbContext>();

await using var provider = services.BuildServiceProvider();
await using (var setupScope = provider.CreateAsyncScope())
    await setupScope.ServiceProvider.GetRequiredService<SmokeDbContext>().Database.EnsureCreatedAsync();

var now = DateTimeOffset.UtcNow;
var familyStore = provider.GetRequiredService<IRefreshTokenFamilyStore>();
await familyStore.SaveAsync(new RefreshTokenFamilyRecord(
    "hash-1", "family-1", "subject-1", now, now.AddHours(1), now.AddDays(7), Consumed: false));
var fetched = await familyStore.GetByHashAsync("hash-1");
var firstConsume = await familyStore.TryConsumeAsync("hash-1");
var secondConsume = await familyStore.TryConsumeAsync("hash-1");
if (fetched is not { FamilyId: "family-1" }
    || firstConsume != RefreshConsumeResult.Consumed
    || secondConsume != RefreshConsumeResult.AlreadyConsumed
    || familyStore is not EfCoreRefreshTokenFamilyStore<SmokeDbContext>)
    throw new InvalidOperationException("Security EF refresh family consumer check failed.");

var denylist = provider.GetRequiredService<ITokenDenylist>();
await denylist.DenyAsync(new TokenDenyEntry("token-id-1", "subject-1", now.AddMinutes(15), "consumer-smoke"));
var denied = await denylist.IsDeniedAsync("token-id-1");
var unknown = await denylist.IsDeniedAsync("token-id-other");
if (!denied || unknown || denylist is not EfCoreTokenDenylist<SmokeDbContext>)
    throw new InvalidOperationException("Security EF token denylist consumer check failed.");

var epochStore = provider.GetRequiredService<ISubjectRevocationEpochStore>();
await epochStore.SetEpochAsync("sub:smoke", now, now.AddDays(31));
await epochStore.SetEpochAsync("sub:smoke", now.AddMinutes(-5), now.AddDays(31));
var epoch = await epochStore.GetEpochAsync("sub:smoke");
var absentEpoch = await epochStore.GetEpochAsync("sub:smoke-other");
if (epoch is not { } seenEpoch
    || seenEpoch.ToUnixTimeSeconds() != now.ToUnixTimeSeconds()
    || absentEpoch is not null
    || epochStore is not EfCoreSubjectRevocationEpochStore<SmokeDbContext>)
    throw new InvalidOperationException("Security EF subject revocation epoch consumer check failed.");

await using (var seedScope = provider.CreateAsyncScope())
{
    var seedContext = seedScope.ServiceProvider.GetRequiredService<SmokeDbContext>();
    seedContext.Set<PermissionRole>().Add(new PermissionRole(1, "admin"));
    await seedContext.SaveChangesAsync();
}
var grantManager = provider.GetRequiredService<EfCorePermissionGrantManager<SmokeDbContext>>();
await grantManager.ReplaceRoleGrantsAsync(1, null,
    [new PermissionGrantRecord(10, 1, "orders", flags: 1), new PermissionGrantRecord(11, 1, "billing", flags: 2)]);
await using (var verifyScope = provider.CreateAsyncScope())
{
    var verifyContext = verifyScope.ServiceProvider.GetRequiredService<SmokeDbContext>();
    var storedCount = await verifyContext.Set<PermissionGrantRecord>().CountAsync(g => g.RoleId == 1);
    if (storedCount != 2 || provider.GetRequiredService<IPermissionGrantProvider>() is not EfCorePermissionGrantProvider<SmokeDbContext>)
        throw new InvalidOperationException("Security EF permission grant consumer check failed.");
}
Console.WriteLine("Isolated PubSoft.Security.EntityFrameworkCore consumer persistence check passed.");

sealed class SmokeTenantContext : ITenantContext
{
    public long? TenantId => null;
}

sealed class SmokeDbContext(DbContextOptions<SmokeDbContext> options) : PubSoftDbContext(options, new SmokeTenantContext())
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ConfigurePubSoftSecurityState();
        modelBuilder.ConfigurePubSoftPermissionGrants();
    }
}
