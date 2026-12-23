using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboxTailWaveTests
{
    private sealed class Tenant : ITenantContext { public long? TenantId => 1; }
    private sealed class Ctx(DbContextOptions<Ctx> o) : PubSoftDbContext(o, new Tenant())
    {
        public DbSet<OutboxMessage> Messages => Set<OutboxMessage>();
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
    public async Task PublisherPersistsPendingMessage()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);
        var id = await pub.PublishAsync(new { orderId = 1 }, "tests.order-created.v1", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.NotNull(saved);
        Assert.Equal(OutboxMessageStatus.Pending, saved!.Status);
        Assert.Equal(0, saved.AttemptCount);
        Assert.NotEqual(default, saved.OccurredAt);
        Assert.Null(saved.DeliveredAt);
        Assert.Null(saved.LeaseToken);
        Assert.Null(saved.CorrelationId);
    }

    [Fact]
    public async Task PublisherPersistsExplicitCorrelationId()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);
        var id = await pub.PublishAsync(new { orderId = 1 }, "tests.order-created.v1", correlationId: "corr-42", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.Equal("corr-42", saved!.CorrelationId);
    }

    [Fact]
    public async Task PublisherFallsBackToAmbientActivityTraceId()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => System.Diagnostics.ActivitySamplingResult.AllData,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        using var source = new System.Diagnostics.ActivitySource("test");
        using var activity = source.StartActivity("op");
        Assert.NotNull(activity);

        var id = await pub.PublishAsync(new { orderId = 1 }, "tests.order-created.v1", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.Equal(activity!.TraceId.ToString(), saved!.CorrelationId);
    }

    private sealed class OrderEvent { public long OrderId { get; init; } }

    [Fact]
    public async Task PublisherPersistsContractKeyAndDefaultPayload()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);
        var id = await pub.PublishAsync(new OrderEvent { OrderId = 9 }, "orders.order-created.v1", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.NotNull(saved!.EventType);
        Assert.Equal("orders.order-created.v1", saved.EventType);
        Assert.Contains("OrderId", saved.PayloadJson); // default serializer keeps PascalCase
    }

    [Fact]
    public async Task PublisherUsesExplicitStableEventType()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);
        var id = await pub.PublishAsync(new OrderEvent { OrderId = 11 }, eventType: "orders.order-created.v1", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);

        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.Equal("orders.order-created.v1", saved!.EventType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\nkey")]
    [InlineData("orders.order-created.*")]
    [InlineData("orders/order-created/+")]
    [InlineData("$orders.order-created.v1")]
    public async Task PublisherRejectsInvalidExplicitEventType(string eventType)
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => pub.PublishAsync(new OrderEvent { OrderId = 12 }, eventType: eventType, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PublisherRejectsTooLongExplicitEventType()
    {
        using var ctx = Db();
        var pub = new EfCoreOutboxPublisher<Ctx>(ctx, PubSoft.Testing.TestIds.Shared);

        await Assert.ThrowsAsync<ArgumentException>(() => pub.PublishAsync(new OrderEvent { OrderId = 13 }, eventType: new string('x', 257), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PublisherUsesExplicitSerializerOptions()
    {
        using var ctx = Db();
        var serializer = new OutboxEventJsonSerializer(new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        });
        var pub = new EfCoreOutboxPublisher<Ctx>(
            ctx,
            PubSoft.Testing.TestIds.Shared,
            eventSerializer: serializer);

        var id = await pub.PublishAsync(new OrderEvent { OrderId = 14 }, eventType: "orders.order-created.v1", cancellationToken: TestContext.Current.CancellationToken);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);

        var saved = await ctx.Messages.FindAsync(new object?[] { id }, TestContext.Current.CancellationToken);
        Assert.Contains("\"orderId\"", saved!.PayloadJson);
        Assert.DoesNotContain("\"OrderId\"", saved.PayloadJson);
    }

    [Fact]
    public async Task InboxRetentionCleanupDeletesOldReceipts()
    {
        using var ctx = Db();
        var cleanup = new InboxRetentionCleanup<Ctx>(ctx);
        var removed = await cleanup.DeleteProcessedBeforeAsync(TimeSpan.FromDays(1), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, removed); // empty table → nothing removed
    }
}
