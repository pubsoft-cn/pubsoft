using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing;
using PubSoft.Auditing.Outbox;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboxAuditSinkWaveTests
{
    private sealed class TestTenant(long? tenantId) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }

    private sealed class Ctx(
        DbContextOptions<Ctx> options,
        ITenantContext tenantContext) : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<OutboxMessage> Messages => Set<OutboxMessage>();
        public DbSet<BusinessRow> BusinessRows => Set<BusinessRow>();
        protected override void OnModelCreating(ModelBuilder b)
        {
            base.OnModelCreating(b);
            b.ConfigurePubSoftOutbox();
        }
    }

    private sealed class BusinessRow
    {
        public long Id { get; set; }
        public string? Name { get; set; }
    }

    private static async Task<(SqliteConnection, ServiceProvider, AsyncServiceScope)> CreateScopeAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<Ctx>(options => options.UseSqlite(connection));
        services.AddSingleton<ITenantContext>(new TestTenant(1));
        services.AddSingleton<PubSoft.Core.IIdGenerator>(PubSoft.Testing.TestIds.Shared);
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var shared = scope.ServiceProvider.GetRequiredService<Ctx>();
        await shared.Database.EnsureCreatedAsync();
        return (connection, provider, scope);
    }

    private static AuditRequestSnapshot CreateSnapshot(bool success = true, int statusCode = 200)
        => new(
            new AuditRequestContext(DateTimeOffset.UtcNow, "POST", "/api/orders"),
            new AuditBusinessContext("order", "created", "order-1", null),
            Success: success, StatusCode: statusCode, FailureCode: null, Duration: TimeSpan.FromMilliseconds(50),
            Changes: []);

    [Fact]
    public async Task WritePublishesSnapshotToOutbox()
    {
        var (connection, provider, scope) = await CreateScopeAsync();
        await using (connection)
        await using (provider)
        await using (scope)
        {
            var sink = new OutboxAuditSnapshotSink<Ctx>(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<Ctx>>(),
                scope.ServiceProvider);
            await sink.WriteAsync(CreateSnapshot(), TestContext.Current.CancellationToken);

            var verification = scope.ServiceProvider.GetRequiredService<Ctx>();
            var msg = Assert.Single(await verification.Messages.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(OutboxAuditSnapshotSink<Ctx>.TargetModule, msg.TargetModule);
            Assert.Equal(OutboxAuditSnapshotSink<Ctx>.SnapshotEventType, msg.EventType);
            Assert.Contains("/api/orders", msg.PayloadJson); // snapshot serialized into payload
            Assert.Equal(OutboxMessageStatus.Pending, msg.Status);
        }
    }

    [Fact]
    public async Task WriteDoesNotCommitForeignTrackedChanges()
    {
        // Wave regression, mirroring the EF sink isolation guarantee: the audit-outbox write
        // must go through an isolated context. Staging in the shared request context would
        // commit whatever business state a failing request left tracked.
        var (connection, provider, scope) = await CreateScopeAsync();
        await using (connection)
        await using (provider)
        await using (scope)
        {
            var shared = scope.ServiceProvider.GetRequiredService<Ctx>();
            shared.BusinessRows.Add(new BusinessRow { Name = "must-not-commit" });

            var sink = new OutboxAuditSnapshotSink<Ctx>(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<Ctx>>(),
                scope.ServiceProvider);
            await sink.WriteAsync(CreateSnapshot(success: false, statusCode: 500), TestContext.Current.CancellationToken);

            // Fresh tracker over the same database: the outbox row is persisted...
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<Ctx>>();
            await using var verification = new Ctx(options, new TestTenant(1));
            Assert.Single(await verification.Messages.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            // ...but the foreign business change is NOT - no phantom commit rode along.
            Assert.Empty(await verification.BusinessRows.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task NullSnapshotRejected()
    {
        var (connection, provider, scope) = await CreateScopeAsync();
        await using (connection)
        await using (provider)
        await using (scope)
        {
            var sink = new OutboxAuditSnapshotSink<Ctx>(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<Ctx>>(),
                scope.ServiceProvider);
            await Assert.ThrowsAsync<ArgumentNullException>(() => sink.WriteAsync(null!, TestContext.Current.CancellationToken).AsTask());
        }
    }
}
