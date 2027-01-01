using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboxDeadLetterOperationsTests
{
    private sealed class Tenant(long? tenantId) : ITenantContext
    {
        public long? TenantId { get; } = tenantId;
    }

    private sealed class Ctx(DbContextOptions<Ctx> options, ITenantContext tenant)
        : PubSoftDbContext(options, tenant)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftOutbox();
        }
    }

    private static (Ctx Context, string ConnectionString) Db(long? tenantId = 7, string? connectionString = null)
    {
        connectionString ??= $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var options = new DbContextOptionsBuilder<Ctx>().UseSqlite(connectionString).Options;
        var context = new Ctx(options, new Tenant(tenantId));
        context.Database.OpenConnection();
        context.Database.EnsureCreated();
        return (context, connectionString);
    }

    private static OutboxMessage Message(long id, string eventType = "facts.settled.v1", int maxAttempts = 1)
        => new(id,
            eventType,
            """{"factId":"f-1"}""",
            targetModule: "billing",
            aggregateKey: "aggregate-1",
            occurredAt: DateTimeOffset.UtcNow.AddMinutes(-3),
            maxAttempts: maxAttempts,
            correlationId: "corr-dead-1");

    private static async Task<long> DeadLetterOneAsync(Ctx context, string eventType = "facts.settled.v1")
    {
        var message = Message(PubSoft.Testing.TestIds.Next(), eventType);
        context.Set<OutboxMessage>().Add(message);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var store = new EfCoreOutboxStore<Ctx>(context);
        var claimed = Assert.Single(await store.ClaimBatchAsync(TestContext.Current.CancellationToken));
        Assert.True(await store.MarkFailedAsync(claimed.Id, claimed.LeaseToken!.Value, "DispatchFailed", TestContext.Current.CancellationToken));
        context.ChangeTracker.Clear();
        return claimed.Id;
    }

    [Fact]
    public async Task QueryPayloadAndCountsExposeMetadataWithoutPayloadInListRows()
    {
        using var context = Db().Context;
        var id = await DeadLetterOneAsync(context);
        await DeadLetterOneAsync(context, "other.event.v1");
        var operations = new EfCoreOutboxDeadLetterOperations<Ctx>(context);

        var page = await operations.QueryDeadLettersAsync(new OutboxDeadLetterQuery
        {
            EventType = "facts.settled.v1",
            AggregateKey = "aggregate-1",
            CorrelationId = "corr-dead-1"
        }, TestContext.Current.CancellationToken);

        var row = Assert.Single(page.Items);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(id, row.Id);
        Assert.Equal(OutboxMessageStatus.DeadLetter, row.Status);
        Assert.Equal("DispatchFailed", row.LastErrorCode);
        Assert.Equal(1, row.AttemptCount);
        Assert.Equal(0, row.RequeueCount);

        var counts = await operations.GetCountsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, counts.DeadLetter);
        Assert.Equal(0, counts.Pending);

        var payload = await operations.GetPayloadAsync(id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(payload);
        Assert.Equal("facts.settled.v1", payload.EventType);
        Assert.Contains("f-1", payload.PayloadJson);
    }

    [Fact]
    public async Task ControlledRequeueAtomicallyReturnsDeadLetterToPendingAndRecordsOperatorReason()
    {
        using var context = Db().Context;
        var id = await DeadLetterOneAsync(context);
        var operations = new EfCoreOutboxDeadLetterOperations<Ctx>(context);

        var result = await operations.RequeueAsync(id, "operator reviewed poison payload", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(OutboxRequeueOutcome.Requeued, result.Outcome);
        var row = await context.Set<OutboxMessage>().SingleAsync(message => message.Id == id, TestContext.Current.CancellationToken);
        Assert.Equal(OutboxMessageStatus.Pending, row.Status);
        Assert.Equal(0, row.AttemptCount);
        Assert.Equal(1, row.RequeueCount);
        Assert.Equal("operator reviewed poison payload", row.LastRequeueReason);
        Assert.NotNull(row.LastRequeuedAt);
        Assert.Null(row.LeaseToken);
        Assert.Null(row.LeaseExpiresAt);
        Assert.Null(row.NextAttemptAt);
        Assert.Null(row.DeliveredAt);
        Assert.Equal("DispatchFailed", row.LastErrorCode); // retained as forensic evidence of the failed campaign

        var second = await operations.RequeueAsync(id, "second attempt", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(OutboxRequeueOutcome.NotDeadLetter, second.Outcome);
        Assert.Equal(OutboxMessageStatus.Pending, second.CurrentStatus);
        var missing = await operations.RequeueAsync(PubSoft.Testing.TestIds.Next(), "missing", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(OutboxRequeueOutcome.NotFound, missing.Outcome);
    }

    [Fact]
    public async Task TenantScopeHidesForeignRowsUntilExplicitOperatorOptIn()
    {
        var (owner, connectionString) = Db(tenantId: 7);
        await using var keepAlive = owner;
        var id = await DeadLetterOneAsync(owner);

        var foreignOptions = new DbContextOptionsBuilder<Ctx>().UseSqlite(connectionString).Options;
        await using var foreign = new Ctx(foreignOptions, new Tenant(8));
        var operations = new EfCoreOutboxDeadLetterOperations<Ctx>(foreign);

        var hiddenPage = await operations.QueryDeadLettersAsync(new OutboxDeadLetterQuery(), TestContext.Current.CancellationToken);
        Assert.Empty(hiddenPage.Items);
        Assert.Null(await operations.GetPayloadAsync(id, cancellationToken: TestContext.Current.CancellationToken));
        var hidden = await operations.RequeueAsync(id, "cross-scope attempt", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(OutboxRequeueOutcome.NotFound, hidden.Outcome);

        var optedIn = await operations.RequeueAsync(id, "platform operator reviewed", includeAllTenants: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(OutboxRequeueOutcome.Requeued, optedIn.Outcome);
    }

    [Fact]
    public async Task StoreClaimsOnlyRowsInsideTheCurrentTenantScope()
    {
        var (owner, connectionString) = Db(tenantId: 7);
        await using var keepAlive = owner;
        var pending = Message(PubSoft.Testing.TestIds.Next(), "tenant.scoped.v1");
        owner.Set<OutboxMessage>().Add(pending);
        await owner.SaveChangesAsync(TestContext.Current.CancellationToken);

        var options = new DbContextOptionsBuilder<Ctx>().UseSqlite(connectionString).Options;
        await using var foreign = new Ctx(options, new Tenant(8));
        Assert.Empty(await new EfCoreOutboxStore<Ctx>(foreign).ClaimBatchAsync(TestContext.Current.CancellationToken));

        await using var host = new Ctx(options, new Tenant(null));
        Assert.Empty(await new EfCoreOutboxStore<Ctx>(host).ClaimBatchAsync(TestContext.Current.CancellationToken));

        var claimed = Assert.Single(await new EfCoreOutboxStore<Ctx>(owner).ClaimBatchAsync(TestContext.Current.CancellationToken));
        Assert.Equal(pending.Id, claimed.Id);
    }

    [Fact]
    public async Task ValidationAndPagingAreBounded()
    {
        using var context = Db().Context;
        var operations = new EfCoreOutboxDeadLetterOperations<Ctx>(context);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => operations.GetPayloadAsync(0, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => operations.RequeueAsync(1, "", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => operations.RequeueAsync(1, new string('x', 257), cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => operations.QueryDeadLettersAsync(new OutboxDeadLetterQuery
        {
            OccurredAfter = DateTimeOffset.UtcNow,
            OccurredBefore = DateTimeOffset.UtcNow.AddMinutes(-1)
        }, TestContext.Current.CancellationToken));

        var uncounted = await operations.QueryDeadLettersAsync(new OutboxDeadLetterQuery
        {
            IncludeTotalCount = false,
            Take = 999,
            Skip = int.MaxValue
        }, TestContext.Current.CancellationToken);
        Assert.Equal(-1, uncounted.TotalCount);
    }
}
