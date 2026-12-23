using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class InboxProcessorWaveTests
{
    private sealed class Tenant : ITenantContext { public long? TenantId => 1; }
    private sealed class Ctx(DbContextOptions<Ctx> o) : PubSoftDbContext(o, new Tenant())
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
        var c = new Ctx(new DbContextOptionsBuilder<Ctx>().UseSqlite("Data Source=:memory:").Options);
        c.Database.OpenConnection();
        c.Database.EnsureCreated();
        return c;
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
    public async Task InvalidArgsRejected()
    {
        using var ctx = Db();
        var p = new EfCoreInboxMessageProcessor<Ctx>(ctx);
        await Assert.ThrowsAsync<ArgumentException>(() => p.ProcessOnceAsync("c", 0L, _ => Task.CompletedTask, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => p.ProcessOnceAsync("c", PubSoft.Testing.TestIds.Next(), null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => p.ProcessOnceAsync(" ", PubSoft.Testing.TestIds.Next(), _ => Task.CompletedTask, TestContext.Current.CancellationToken));
    }
}
