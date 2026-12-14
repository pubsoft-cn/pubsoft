using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore.Auditing;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Regression tests for the framework-debt trap class: misconfigurations that used to
/// degrade behavior silently must now fail loud, and false-success writes must be impossible.
/// </summary>
public sealed class FrameworkDebtGuardTests
{
    [Fact]
    public async Task ReDeletingSoftDeletedRowThrowsWithPurgeGuidance()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<GuardDbContext>().UseSqlite(connection).Options;

        await using (var seed = CreateContext(options))
        {
            await seed.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            seed.Records.Add(new GuardRecord { Id = 1 });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
            seed.Records.Remove(await seed.Records.SingleAsync(TestContext.Current.CancellationToken));
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var purging = CreateContext(options);
        var zombie = await purging.Records.IgnoreQueryFilters().SingleAsync(TestContext.Current.CancellationToken);
        purging.Records.Remove(zombie);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => purging.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Contains("already soft-deleted", ex.Message);
        Assert.Contains("ExecuteDeleteAsync", ex.Message);
    }

    [Fact]
    public async Task StartupValidatorThrowsWhenAuditEntitiesUnmapped()
    {
        var services = BaseServices();
        services.AddScoped<UnmappedGuardDbContext>();
        services.AddPubSoftEfCoreAuditPersistence<UnmappedGuardDbContext>();
        await using var provider = services.BuildServiceProvider();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunStartupValidators(provider));
        Assert.Contains("ConfigurePubSoftAuditPersistence", ex.Message);
    }

    [Fact]
    public async Task StartupValidatorPassesWhenAuditEntitiesMapped()
    {
        var services = BaseServices();
        services.AddScoped<GuardDbContext>();
        services.AddPubSoftEfCoreAuditPersistence<GuardDbContext>();
        await using var provider = services.BuildServiceProvider();

        await RunStartupValidators(provider);
    }

    [Fact]
    public async Task StartupValidatorThrowsWhenHookCannotReachConstructor()
    {
        var services = BaseServices();
        services.AddScoped<HooklessGuardDbContext>();
        services.AddPubSoftAuditChangeCapture();
        services.AddPubSoftEfCoreAuditPersistence<HooklessGuardDbContext>();
        await using var provider = services.BuildServiceProvider();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunStartupValidators(provider));
        Assert.Contains("ISaveChangesHook", ex.Message);
        Assert.Contains("saveChangesHook", ex.Message);
    }

    [Fact]
    public async Task StartupValidatorPassesWhenHookPassthroughDeclared()
    {
        var services = BaseServices();
        services.AddScoped<GuardDbContext>();
        services.AddPubSoftAuditChangeCapture();
        services.AddPubSoftEfCoreAuditPersistence<GuardDbContext>();
        await using var provider = services.BuildServiceProvider();

        await RunStartupValidators(provider);
    }

    private static async Task RunStartupValidators(ServiceProvider provider)
    {
        foreach (var hosted in provider.GetRequiredService<IEnumerable<IHostedService>>())
            await hosted.StartAsync(TestContext.Current.CancellationToken);
    }

    private static ServiceCollection BaseServices()
    {
        var services = new ServiceCollection();
        var options = new DbContextOptionsBuilder<GuardDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        services.AddSingleton(options);
        services.AddSingleton(new DbContextOptionsBuilder<HooklessGuardDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options);
        services.AddSingleton(new DbContextOptionsBuilder<UnmappedGuardDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options);
        services.AddSingleton<ITenantContext>(new TenantContext(null));
        return services;
    }

    private static GuardDbContext CreateContext(DbContextOptions<GuardDbContext> options)
        => new(options, new TenantContext(null));

    private sealed record TenantContext(long? TenantId) : ITenantContext;

    private sealed class GuardRecord : ISoftDelete
    {
        public int Id { get; set; }
        public bool IsDeleted { get; set; }
        public long? DeleterId { get; set; }
        public DateTime? DeletionTime { get; set; }
    }

    /// <summary>Correctly assembled context: audit entities mapped, hook passthrough declared.</summary>
    private sealed class GuardDbContext(
        DbContextOptions<GuardDbContext> options,
        ITenantContext tenantContext,
        ISaveChangesHook? saveChangesHook = null)
        : PubSoftDbContext(options, tenantContext, saveChangesHook: saveChangesHook)
    {
        public DbSet<GuardRecord> Records => Set<GuardRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }

    /// <summary>Audit entities deliberately unmapped - the T8 misconfiguration.</summary>
    private sealed class UnmappedGuardDbContext(
        DbContextOptions<UnmappedGuardDbContext> options,
        ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<GuardRecord> Records => Set<GuardRecord>();
    }

    /// <summary>Entities mapped but constructor cannot receive the hook - the T11 misconfiguration.</summary>
    private sealed class HooklessGuardDbContext(
        DbContextOptions<HooklessGuardDbContext> options,
        ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<GuardRecord> Records => Set<GuardRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }
}
