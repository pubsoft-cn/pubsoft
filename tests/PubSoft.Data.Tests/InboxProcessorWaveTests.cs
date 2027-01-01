using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class InboxProcessorWaveTests
{
    private sealed class Tenant(long? tenantId = 1) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }

    private sealed class Ctx(DbContextOptions<Ctx> options, ITenantContext tenant)
        : PubSoftDbContext(options, tenant)
    {
        public DbSet<InboxReceipt> Receipts => Set<InboxReceipt>();
        protected override void OnModelCreating(ModelBuilder b)
        {
            base.OnModelCreating(b);
            b.ConfigurePubSoftOutbox();
        }
    }

    private static Ctx Db()
    {
        var c = new Ctx(new DbContextOptionsBuilder<Ctx>().UseSqlite("Data Source=:memory:").Options, new Tenant());
        c.Database.OpenConnection();
        c.Database.EnsureCreated();
        return c;
    }

    private static (Ctx Owner, DbContextOptions<Ctx> Options) SharedDb(long? tenantId, string connectionString)
    {
        var options = new DbContextOptionsBuilder<Ctx>().UseSqlite(connectionString).Options;
        var context = new Ctx(options, new Tenant(tenantId));
        context.Database.OpenConnection();
        context.Database.EnsureCreated();
        return (context, options);
    }

    [Fact]
    public async Task ProcessOnceInsertsReceiptAndRunsHandler()
    {
        using var ctx = Db();
        var p = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        var id = PubSoft.Testing.TestIds.Next();
        var ran = 0;
        Assert.True(await p.ProcessOnceAsync("c1", id, _ => { ran++; return Task.CompletedTask; }, TestContext.Current.CancellationToken));
        Assert.Equal(1, ran);
        Assert.Equal(1, await ctx.Receipts.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DuplicateMessageIdSkipsHandler()
    {
        using var ctx = Db();
        var p = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        var id = PubSoft.Testing.TestIds.Next();
        var ran = 0;
        await p.ProcessOnceAsync("c1", id, _ => { ran++; return Task.CompletedTask; }, TestContext.Current.CancellationToken);
        Assert.False(await p.ProcessOnceAsync("c1", id, _ => { ran++; return Task.CompletedTask; }, TestContext.Current.CancellationToken)); // dedup
        Assert.Equal(1, ran); // handler ran once only
    }

    [Fact]
    public async Task DedupIsPerConsumer()
    {
        using var ctx = Db();
        var p = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        var id = PubSoft.Testing.TestIds.Next();
        Assert.True(await p.ProcessOnceAsync("c1", id, _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.True(await p.ProcessOnceAsync("c2", id, _ => Task.CompletedTask, TestContext.Current.CancellationToken)); // different consumer → new receipt
        Assert.Equal(2, await ctx.Receipts.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WatermarkQueryReportsCommittedReceiptProgress()
    {
        using var ctx = Db();
        var processor = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        await processor.ProcessOnceAsync("c1", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        await processor.ProcessOnceAsync("c1", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        await processor.ProcessOnceAsync("c2", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        var query = new EfCoreInboxConsumerStatusQuery<Ctx>(ctx);
        var watermark = Assert.Single(await query.GetWatermarksAsync("c1", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("c1", watermark.ConsumerName);
        Assert.Equal(1, watermark.TenantId);
        Assert.Equal(2, watermark.ProcessedCount);
        Assert.True(watermark.LastProcessedAtUtc > DateTimeOffset.UnixEpoch);

        Assert.Empty(await query.GetWatermarksAsync("missing", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WatermarkQueryIsTenantFailClosedUntilExplicitOptIn()
    {
        var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var (owner, options) = SharedDb(1, connectionString);
        await using var keepAlive = owner;
        await using var foreign = new Ctx(options, new Tenant(2));
        await new EfCoreInboxMessageProcessor<Ctx>(owner).ProcessOnceAsync(
            "shared-consumer", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        await new EfCoreInboxMessageProcessor<Ctx>(foreign).ProcessOnceAsync(
            "shared-consumer", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        var ownerRows = await new EfCoreInboxConsumerStatusQuery<Ctx>(owner)
            .GetWatermarksAsync("shared-consumer", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1L, Assert.Single(ownerRows).TenantId);
        var foreignRows = await new EfCoreInboxConsumerStatusQuery<Ctx>(foreign)
            .GetWatermarksAsync("shared-consumer", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2L, Assert.Single(foreignRows).TenantId);

        var allRows = await new EfCoreInboxConsumerStatusQuery<Ctx>(foreign)
            .GetWatermarksAsync("shared-consumer", includeAllTenants: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, allRows.Count);
        Assert.Contains(allRows, row => row.TenantId == 1L);
        Assert.Contains(allRows, row => row.TenantId == 2L);
    }

    [Fact]
    public async Task InvalidArgsRejected()
    {
        using var ctx = Db();
        var p = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        await Assert.ThrowsAsync<ArgumentException>(() => p.ProcessOnceAsync("c", 0L, _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => p.ProcessOnceAsync("c", PubSoft.Testing.TestIds.Next(), null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => p.ProcessOnceAsync(" ", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken));
    }
}
