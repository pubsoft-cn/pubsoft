using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore.Auditing;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Wave-5 regression: the audit sink must write through an isolated context. Saving on the
/// shared request context would commit whatever business state the request left tracked -
/// including changes belonging to a request that is now failing.
/// </summary>
public sealed class AuditSinkIsolationWaveTests
{
    [Fact]
    public async Task AuditWriteDoesNotCommitForeignTrackedChanges()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<TestCtx>(options => options.UseSqlite(connection));
        services.AddSingleton<ITenantContext>(new TestTenant(42));
        services.AddSingleton<PubSoft.Core.IIdGenerator>(PubSoft.Testing.TestIds.Shared);
        services.AddPubSoftEfCoreAuditPersistence<TestCtx>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var shared = scope.ServiceProvider.GetRequiredService<TestCtx>();
        await shared.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        // Simulate a failed request: a business entity sits tracked but uncommitted.
        shared.BusinessRows.Add(new BusinessRow { Name = "must-not-commit" });

        var sink = scope.ServiceProvider.GetServices<IAuditSnapshotSink>()
            .OfType<EfCoreAuditSnapshotSink<TestCtx>>().Single();
        var snapshot = new AuditRequestSnapshot(
            new AuditRequestContext(DateTimeOffset.UtcNow, "POST", "/orders"),
            new AuditBusinessContext("orders", "create", "Order", "o-1"),
            Success: false,
            StatusCode: 500,
            FailureCode: "boom",
            Duration: TimeSpan.FromMilliseconds(9),
            Changes: Array.Empty<AuditEntityChange>());
        await sink.WriteAsync(snapshot, TestContext.Current.CancellationToken);

        // The audit row is persisted - through the isolated context.
        await using var verification = new TestCtx(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<TestCtx>>(), new TestTenant(42));
        Assert.Single(await verification.Set<AuditLogRecord>().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

        // The foreign business change is NOT - the shared tracker is untouched and the
        // database carries no phantom commit from the audit write.
        Assert.Empty(await verification.BusinessRows.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private sealed class BusinessRow
    {
        public long Id { get; set; }
        public string? Name { get; set; }
    }

    private sealed class TestCtx(
        DbContextOptions<TestCtx> options,
        ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<BusinessRow> BusinessRows => Set<BusinessRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }

    private sealed class TestTenant(long? tenantId) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }
}
