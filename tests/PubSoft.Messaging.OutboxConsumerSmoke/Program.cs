using PubSoft.Messaging.Outbox;

// Band-purity consumer proof: the outbox capability package must be consumable without any
// persistence-technology dependency. A custom store implements the three interfaces directly
// and composes with the framework dispatch machinery - exactly what a Mongo/Redis/file-backed
// provider author would write. No EF Core type may appear in this project.
var store = new InMemoryOutboxStore();
var dispatcher = new RecordingDispatcher();
var processor = new OutboxProcessor(store, dispatcher);

// Seed a staged message through the public constructor - store implementations must be able
// to construct these, which is why the record constructors are public.
var message = new OutboxMessage(
    new PubSoft.Core.SnowflakeIdGenerator(1).NextId(),
    "smoke.smoke-event.v1",
    """{"orderId":"order-42"}""",
    targetModule: "billing",
    aggregateKey: "order-42",
    DateTimeOffset.UtcNow,
    maxAttempts: 5,
    correlationId: "corr-1");
store.Seed(message);

var processed = await processor.ProcessBatchAsync();
if (processed != 1
    || dispatcher.Dispatched.Count != 1
    || dispatcher.Dispatched[0].EventType != "smoke.smoke-event.v1"
    || store.Delivered.Count != 1
    || store.Delivered[0] != message.Id)
    throw new InvalidOperationException("Custom-store dispatch machinery smoke check failed.");

// A failing dispatcher must route the message to MarkFailed with the typed error code,
// not lose it - the poison-message protection contract is store-agnostic.
store.Seed(new OutboxMessage(
    new PubSoft.Core.SnowflakeIdGenerator(1).NextId(),
    "smoke.smoke-event.v1",
    "{}",
    null,
    null,
    DateTimeOffset.UtcNow,
    5,
    null));
dispatcher.FailNext = true;
var secondPass = await processor.ProcessBatchAsync();
if (secondPass != 0 || store.Failed.Count != 1 || store.Failed[0].ErrorCode != nameof(InvalidOperationException))
    throw new InvalidOperationException("Custom-store failure attribution smoke check failed.");

// InboxReceipt must likewise be constructible by custom inbox implementations.
var receipt = new InboxReceipt(7L, "consumer", message.Id, DateTimeOffset.UtcNow);
if (receipt.ConsumerName != "consumer" || receipt.TenantId != 7L)
    throw new InvalidOperationException("InboxReceipt construction smoke check failed.");

Console.WriteLine("Isolated PubSoft.Messaging.Outbox consumer smoke check passed.");

sealed class InMemoryOutboxStore : IOutboxStore
{
    private readonly List<OutboxMessage> _pending = [];

    public List<long> Delivered { get; } = [];
    public List<(long Id, string ErrorCode)> Failed { get; } = [];

    public void Seed(OutboxMessage message) => _pending.Add(message);

    public Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(CancellationToken cancellationToken = default)
    {
        var batch = _pending.ToList();
        _pending.Clear();
        foreach (var message in batch)
            message.AcquireLease(Guid.NewGuid(), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
        return Task.FromResult<IReadOnlyList<OutboxMessage>>(batch);
    }

    public Task<bool> MarkDeliveredAsync(long messageId, Guid leaseToken, CancellationToken cancellationToken = default)
    {
        Delivered.Add(messageId);
        return Task.FromResult(true);
    }

    public Task<bool> MarkFailedAsync(long messageId, Guid leaseToken, string errorCode, CancellationToken cancellationToken = default)
    {
        Failed.Add((messageId, errorCode));
        return Task.FromResult(true);
    }
}

sealed class RecordingDispatcher : IOutboxDispatcher
{
    public List<OutboxMessage> Dispatched { get; } = [];
    public bool FailNext { get; set; }

    public Task DispatchAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        if (FailNext)
        {
            FailNext = false;
            throw new InvalidOperationException("injected dispatch failure");
        }

        Dispatched.Add(message);
        return Task.CompletedTask;
    }
}
