using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Messaging.Amqp;
using PubSoft.Messaging.Outbox;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AmqpInboxTests
{
    [Fact]
    public void InboxOptionsDefaults()
    {
        var o = new AmqpInboxOptions();
        Assert.Equal("amqp://guest:guest@localhost:5672/", o.BrokerUri);
        Assert.Equal("pubsoft.outbox.inbox", o.Queue);
        Assert.Equal("pubsoft.outbox", o.Exchange);
        Assert.Equal(ExchangeType.Topic, o.ExchangeType);
        Assert.Equal("outbox.#", o.BindingKey);
        Assert.True(o.DeclareTopology);
        Assert.Equal("default", o.ConsumerName);
        Assert.Equal((ushort)16, o.PrefetchCount);
        Assert.Equal("outbox.", o.EventTypePrefix);
    }

    [Fact]
    public void InboxCtorValidates()
    {
        Assert.Throws<ArgumentException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { BrokerUri = "http://x" }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { Queue = " " }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { ConsumerName = " " }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { PrefetchCount = 0 }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions(), (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { ReconnectJitterRatio = double.NaN }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmqpInboxSubscriber(
            new AmqpInboxOptions { ReconnectJitterRatio = -0.5 }, new FakeInbox(), (_, _, _) => Task.CompletedTask));
    }

    [Theory]
    [InlineData("42", 42L)]
    [InlineData("0", null)]
    [InlineData("-3", null)]
    [InlineData("not-a-number", null)]
    public void ExtractMessageIdReadsLongstrHeader(string? value, long? expected)
    {
        var properties = new BasicProperties
        {
            Headers = value is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [OutboxHeaders.OutboxMessageId] = Encoding.UTF8.GetBytes(value)
                }
        };

        Assert.Equal(expected, AmqpInboxSubscriber.ExtractMessageId(properties));
    }

    [Fact]
    public void ExtractMessageIdReturnsNullWithoutHeaders()
    {
        Assert.Null(AmqpInboxSubscriber.ExtractMessageId(new BasicProperties()));
    }

    [Fact]
    public void ExtractMetadataReadsHeadersAndCorrelationFallback()
    {
        var properties = new BasicProperties
        {
            CorrelationId = "basic-corr",
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [OutboxHeaders.OutboxAggregateKey] = Encoding.UTF8.GetBytes("aggregate-7"),
                [OutboxHeaders.OutboxCorrelationId] = Encoding.UTF8.GetBytes("header-corr")
            }
        };

        Assert.Equal("aggregate-7", AmqpInboxSubscriber.ExtractAggregateKey(properties));
        Assert.Equal("header-corr", AmqpInboxSubscriber.ExtractCorrelationId(properties));
        properties.Headers.Remove(OutboxHeaders.OutboxCorrelationId);
        Assert.Equal("basic-corr", AmqpInboxSubscriber.ExtractCorrelationId(properties));
    }

    [Fact]
    public async Task ContextHandlerReceivesTransportMetadata()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox();
        InboxMessageContext? seen = null;
        var (connection, _) = CreateConnection(channel);
        using var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                ConsumerName = "order-svc",
                ReconnectDelay = TimeSpan.FromMilliseconds(10)
            },
            inbox,
            (message, _) =>
            {
                seen = message;
                return Task.CompletedTask;
            },
            logger: null,
            connectionFactory: _ => Task.FromResult(connection));

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(15, "outbox.order.created", 45, """{"id":45}""",
            aggregateKey: "order-45", correlationId: "corr-amqp-45");
        await channel.WaitForAckAsync();
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(seen);
        Assert.Equal("order.created", seen.EventType);
        Assert.Equal(45, seen.MessageId);
        Assert.Equal("order-45", seen.AggregateKey);
        Assert.Equal("corr-amqp-45", seen.CorrelationId);
        Assert.Equal("""{"id":45}""", seen.PayloadJson);
    }

    [Fact]
    public async Task DeliveryRunsDedupHandlerAndAcks()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox();
        var received = new List<(string EventType, string Payload)>();
        using var subscriber = CreateSubscriber(channel, inbox,
            (eventType, payload, _) =>
            {
                lock (received) received.Add((eventType, payload));
                return Task.CompletedTask;
            });

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(
            deliveryTag: 7,
            routingKey: "outbox.order.created",
            outboxId: 42,
            payload: """{"id":7}""");
        await channel.WaitForAckAsync();
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        var call = Assert.Single(inbox.Calls);
        Assert.Equal("order-svc", call.Consumer);
        Assert.Equal(42, call.Id);
        var delivery = Assert.Single(received);
        Assert.Equal("order.created", delivery.EventType);
        Assert.Equal("""{"id":7}""", delivery.Payload);
        Assert.Equal(7UL, channel.Acks.Single());
        Assert.Empty(channel.Nacks);
        Assert.True(channel.TopologyDeclared);
        Assert.Equal((ushort)16, channel.LastPrefetchCount);
    }

    [Fact]
    public async Task DuplicateDeliveryAcksWithoutReinvokingHandler()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox { Result = false };
        var handlerCalls = 0;
        using var subscriber = CreateSubscriber(channel, inbox,
            (_, _, _) => { Interlocked.Increment(ref handlerCalls); return Task.CompletedTask; });

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(9, "outbox.e", 100, "{}");
        await channel.WaitForAckAsync();
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, handlerCalls);
        Assert.Equal(9UL, channel.Acks.Single());
    }

    [Fact]
    public async Task MessageWithoutOutboxIdIsAckedAndDropped()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox();
        using var subscriber = CreateSubscriber(channel, inbox, (_, _, _) => Task.CompletedTask);

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(3, "outbox.e", outboxId: null, payload: "{}");
        await channel.WaitForAckAsync();
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Empty(inbox.Calls);
        Assert.Equal(3UL, channel.Acks.Single());
    }

    [Fact]
    public async Task StatusTrackerRecordsProcessedDuplicateAndInvalidOutcomes()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox();
        var tracker = new InboxConsumerStatusTracker("amqp", "order-svc");
        var (connection, _) = CreateConnection(channel);
        using var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                ConsumerName = "order-svc",
                ReconnectDelay = TimeSpan.FromMilliseconds(10)
            },
            inbox,
            (_, _, _) => Task.CompletedTask,
            logger: null,
            connectionFactory: _ => Task.FromResult(connection))
        {
            StatusTracker = tracker
        };

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(20, "outbox.e", 100, "{}");
        while (channel.Acks.Count < 1) await Task.Delay(10, TestContext.Current.CancellationToken);
        inbox.Result = false;
        await channel.DeliverAsync(21, "outbox.e", 100, "{}");
        while (channel.Acks.Count < 2) await Task.Delay(10, TestContext.Current.CancellationToken);
        await channel.DeliverAsync(22, "outbox.e", outboxId: null, payload: "{}");
        while (channel.Acks.Count < 3) await Task.Delay(10, TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        var status = tracker.Snapshot();
        Assert.Equal(3, status.TotalReceived);
        Assert.Equal(1, status.TotalProcessed);
        Assert.Equal(1, status.TotalDuplicates);
        Assert.Equal(1, status.TotalDroppedInvalid);
        Assert.Equal(0, status.TotalFailures);
        Assert.NotNull(status.LastProcessedUtc);
        Assert.NotNull(status.LastDuplicateUtc);
        Assert.NotNull(status.LastDroppedInvalidUtc);
    }

    [Fact]
    public async Task HandlerFailureNacksWithRequeue()
    {
        var channel = new FakeChannel();
        var inbox = new FakeInbox();
        using var subscriber = CreateSubscriber(channel, inbox,
            (_, _, _) => throw new InvalidOperationException("handler blew up"));

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(5, "outbox.e", 55, "{}");
        await channel.WaitForNackAsync();
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        var nack = Assert.Single(channel.Nacks);
        Assert.Equal(5UL, nack.DeliveryTag);
        Assert.True(nack.Requeue);
        Assert.Empty(channel.Acks);
    }

    [Fact]
    public async Task ScopedCtorResolvesInboxPerDeliveryAndDisposesScope()
    {
        // Audit: subscriber is a singleton hosted service - a scoped (EF-backed) inbox or
        // handler dependency must not be captured from the root provider. Each delivery gets
        // its own scope; receipt and handler share it; the scope dies with the delivery.
        var channel = new FakeChannel();
        var (connection, _) = CreateConnection(channel);
        var services = new ServiceCollection()
            .AddScoped<FakeInbox>()
            .AddScoped<IInboxMessageProcessor>(sp => sp.GetRequiredService<FakeInbox>())
            .BuildServiceProvider();

        var seen = new List<(IServiceProvider Scope, FakeInbox Inbox)>();
        using var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                ConsumerName = "order-svc",
                ReconnectDelay = TimeSpan.FromMilliseconds(10)
            },
            services.GetRequiredService<IServiceScopeFactory>(),
            (eventType, payload, scopeProvider, _) =>
            {
                var inbox = scopeProvider.GetRequiredService<FakeInbox>();
                lock (seen) seen.Add((scopeProvider, inbox));
                return Task.CompletedTask;
            },
            logger: null,
            connectionFactory: _ => Task.FromResult(connection));

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync();
        await channel.DeliverAsync(7, "outbox.e", 42, "{}");
        await channel.DeliverAsync(8, "outbox.e", 43, "{}");
        while (channel.Acks.Count < 2) await Task.Delay(20, TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, channel.Acks.Count);
        Assert.Equal(2, seen.Count);
        Assert.NotSame(seen[0].Scope, seen[1].Scope);
        Assert.Equal(42, Assert.Single(seen[0].Inbox.Calls).Id);
        Assert.Equal(43, Assert.Single(seen[1].Inbox.Calls).Id);
        foreach (var (scope, _) in seen)
        {
            Assert.Throws<ObjectDisposedException>(() => scope.GetRequiredService<FakeInbox>());
        }
    }

    [Fact]
    public async Task InitialChannelCreationFailureDisposesConnectionBeforeRetry()
    {
        var first = CreateConnection();
        first.State.FailCreateChannel = true;
        var healthyChannel = new FakeChannel();
        var second = CreateConnection(healthyChannel);
        var connections = new Queue<IConnection>([first.Connection, second.Connection]);
        using var subscriber = CreateOwnedSubscriber(
            _ => Task.FromResult(connections.Dequeue()), new FakeInbox());

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await healthyChannel.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, first.State.DisposeCount);
        Assert.Equal(1, second.State.CreateChannelCount);
        Assert.Empty(connections);
    }

    [Fact]
    public async Task InitialSubscribeFailureDisposesChannelAndConnectionBeforeRetry()
    {
        var failingChannel = new FakeChannel { FailTopology = true };
        var first = CreateConnection(failingChannel);
        var healthyChannel = new FakeChannel();
        var second = CreateConnection(healthyChannel);
        var connections = new Queue<IConnection>([first.Connection, second.Connection]);
        using var subscriber = CreateOwnedSubscriber(
            _ => Task.FromResult(connections.Dequeue()), new FakeInbox());

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await healthyChannel.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, failingChannel.DisposeCount);
        Assert.Equal(1, first.State.DisposeCount);
        Assert.True(healthyChannel.TopologyDeclared);
        Assert.Empty(connections);
    }

    [Fact]
    public async Task ConnectionLossLeavesConsumerForAutomaticRecoveryToReviveInPlace()
    {
        var channel = new FakeChannel();
        var (connection, state) = CreateConnection(channel);
        var inbox = new FakeInbox();
        var factoryCalls = 0;
        using var subscriber = CreateOwnedSubscriber(connection, inbox, () => { factoryCalls++; });

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        channel.Open = false;
        await state.RaiseConnectionShutdownAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1300), TestContext.Current.CancellationToken);

        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(1, channel.ConsumeCount);
        Assert.Equal(0, channel.DisposeCount);

        // The connection socket comes back before topology/channel recovery finishes. That
        // window must not be misclassified as an independent channel death.
        state.Open = true;
        await Task.Delay(TimeSpan.FromMilliseconds(1300), TestContext.Current.CancellationToken);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(1, channel.ConsumeCount);
        Assert.Equal(0, channel.DisposeCount);

        // Automatic recovery heals the same channel instance in place; the original consumer
        // subscription therefore resumes without a resubscribe.
        channel.Open = true;
        await state.RaiseRecoverySucceededAsync();
        await channel.DeliverAsync(11, "outbox.e", 101, "{}");
        await channel.WaitForAckAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(101, Assert.Single(inbox.Calls).Id);
        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(1, channel.ConsumeCount);
        Assert.Equal(1, channel.DisposeCount);
    }

    [Fact]
    public async Task IndependentChannelDeathRebuildsConsumerOnSameConnection()
    {
        var first = new FakeChannel();
        var second = new FakeChannel();
        var (connection, state) = CreateConnection(first, second);
        var inbox = new FakeInbox();
        var factoryCalls = 0;
        using var subscriber = CreateOwnedSubscriber(connection, inbox, () => { factoryCalls++; });

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await first.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        first.Open = false; // channel died alone; the connection is still open
        await second.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await first.WaitForDisposeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Equal(1, factoryCalls);
        Assert.Equal(2, state.CreateChannelCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.True(second.TopologyDeclared);
        Assert.Equal((ushort)16, second.LastPrefetchCount);

        await second.DeliverAsync(12, "outbox.e", 202, "{}");
        await second.WaitForAckAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(202, Assert.Single(inbox.Calls).Id);
        Assert.Equal(12UL, second.Acks.Single());
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Fact]
    public async Task DeadChannelDisposeFailureDoesNotDiscardReplacement()
    {
        var first = new FakeChannel { ThrowOnDispose = true };
        var second = new FakeChannel();
        var (connection, state) = CreateConnection(first, second);
        var inbox = new FakeInbox();
        using var subscriber = CreateOwnedSubscriber(connection, inbox);

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await first.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        first.Open = false;
        await second.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await first.WaitForDisposeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        // The replacement is committed before the dead channel is disposed. A disposal
        // failure is a resource-cleanup problem, not a reason to tear down the live consumer.
        Assert.Equal(0, second.DisposeCount);
        await second.DeliverAsync(13, "outbox.e", 303, "{}");
        await second.WaitForAckAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(303, Assert.Single(inbox.Calls).Id);
        Assert.Equal(2, state.CreateChannelCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Fact]
    public async Task BrokerCancelledConsumerResubscribesOnSameChannel()
    {
        var channel = new FakeChannel();
        var (connection, state) = CreateConnection(channel);
        var inbox = new FakeInbox();
        var factoryCalls = 0;
        using var subscriber = CreateOwnedSubscriber(connection, inbox, () => { factoryCalls++; });

        await subscriber.StartAsync(TestContext.Current.CancellationToken);
        await channel.WaitForConsumeAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        // The broker cancels the consumer (queue deleted or management cancel) while the
        // channel and connection stay healthy. Automatic recovery never restores that —
        // the subscriber must resubscribe in place on the same channel.
        await channel.CancelConsumerAsync();
        for (var i = 0; i < 100 && channel.ConsumeCount < 2; i++)
            await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(2, channel.ConsumeCount);
        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(0, channel.DisposeCount);

        await channel.DeliverAsync(14, "outbox.e", 404, "{}");
        await channel.WaitForAckAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await subscriber.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(404, Assert.Single(inbox.Calls).Id);
    }

    private static AmqpInboxSubscriber CreateSubscriber(
        FakeChannel channel,
        IInboxMessageProcessor inbox,
        Func<string, string, CancellationToken, Task> handler)
    {
        var (connection, _) = CreateConnection(channel);
        return new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                ConsumerName = "order-svc",
                ReconnectDelay = TimeSpan.FromMilliseconds(10)
            },
            inbox,
            handler,
            logger: null,
            connectionFactory: _ => Task.FromResult(connection));
    }

    private static AmqpInboxSubscriber CreateOwnedSubscriber(
        IConnection connection,
        IInboxMessageProcessor inbox,
        Action? connectionFactoryCalled = null)
        => CreateOwnedSubscriber(_ =>
        {
            connectionFactoryCalled?.Invoke();
            return Task.FromResult(connection);
        }, inbox);

    private static AmqpInboxSubscriber CreateOwnedSubscriber(
        Func<CancellationToken, Task<IConnection>> connectionFactory,
        IInboxMessageProcessor inbox)
        => new(
            new AmqpInboxOptions
            {
                ConsumerName = "order-svc",
                ReconnectDelay = TimeSpan.FromMilliseconds(10)
            },
            inbox,
            (_, _, _) => Task.CompletedTask,
            logger: null,
            connectionFactory: connectionFactory);

    private static (IConnection Connection, FakeConnectionProxy State) CreateConnection(params IChannel[] channels)
    {
        var connection = DispatchProxy.Create<IConnection, FakeConnectionProxy>();
        var state = (FakeConnectionProxy)(object)connection;
        foreach (var channel in channels)
            state.Channels.Enqueue(channel);
        return (connection, state);
    }

    private class FakeConnectionProxy : DispatchProxy
    {
        private AsyncEventHandler<ShutdownEventArgs>? _connectionShutdownHandlers;
        private AsyncEventHandler<AsyncEventArgs>? _recoverySucceededHandlers;

        public readonly Queue<IChannel> Channels = new();
        public readonly List<IChannel> CreatedChannels = [];
        public bool Open = true;
        public bool FailCreateChannel;
        public int DisposeCount;
        public int CreateChannelCount;

        public async Task RaiseConnectionShutdownAsync()
        {
            Open = false;
            foreach (var channel in CreatedChannels.OfType<FakeChannel>())
                channel.Open = false;

            if (_connectionShutdownHandlers is null)
                return;
            var shutdown = new ShutdownEventArgs(
                ShutdownInitiator.Library, 541, "connection lost",
                new InvalidOperationException("connection lost"), CancellationToken.None);
            foreach (var handler in _connectionShutdownHandlers.GetInvocationList())
                await ((AsyncEventHandler<ShutdownEventArgs>)handler)(this, shutdown).ConfigureAwait(false);
        }

        public async Task RaiseRecoverySucceededAsync()
        {
            if (_recoverySucceededHandlers is null)
                return;
            foreach (var handler in _recoverySucceededHandlers.GetInvocationList())
                await ((AsyncEventHandler<AsyncEventArgs>)handler)(this, AsyncEventArgs.Empty).ConfigureAwait(false);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_IsOpen")
                return Open;
            if (targetMethod?.Name == nameof(IConnection.CreateChannelAsync))
            {
                CreateChannelCount++;
                if (FailCreateChannel)
                    return Task.FromException<IChannel>(new InvalidOperationException("channel creation failed"));
                var channel = Channels.Dequeue();
                CreatedChannels.Add(channel);
                return Task.FromResult(channel);
            }
            if (targetMethod?.Name == "add_ConnectionShutdownAsync")
            {
                _connectionShutdownHandlers += (AsyncEventHandler<ShutdownEventArgs>)args![0]!;
                return null;
            }
            if (targetMethod?.Name == "remove_ConnectionShutdownAsync")
            {
                _connectionShutdownHandlers -= (AsyncEventHandler<ShutdownEventArgs>)args![0]!;
                return null;
            }
            if (targetMethod?.Name == "add_RecoverySucceededAsync")
            {
                _recoverySucceededHandlers += (AsyncEventHandler<AsyncEventArgs>)args![0]!;
                return null;
            }
            if (targetMethod?.Name == "remove_RecoverySucceededAsync")
            {
                _recoverySucceededHandlers -= (AsyncEventHandler<AsyncEventArgs>)args![0]!;
                return null;
            }
            if (targetMethod?.Name is "add_ConnectionRecoveryErrorAsync" or "remove_ConnectionRecoveryErrorAsync")
                return null;
            if (targetMethod?.Name is nameof(IDisposable.Dispose) or nameof(IAsyncDisposable.DisposeAsync))
            {
                DisposeCount++;
                Open = false;
                return targetMethod.Name == nameof(IAsyncDisposable.DisposeAsync) ? ValueTask.CompletedTask : null;
            }
            throw new NotImplementedException(targetMethod?.Name);
        }
    }

    private sealed class FakeInbox : IInboxMessageProcessor
    {
        public bool Result { get; set; } = true;
        public List<(string Consumer, long Id)> Calls { get; } = [];

        public async Task<bool> ProcessOnceAsync(
            string consumerName,
            long messageId,
            Func<CancellationToken, Task> handler,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((consumerName, messageId));
            if (!Result) return false;
            await handler(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private sealed class FakeChannel : IChannel
    {
        private readonly TaskCompletionSource _consumeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _acked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _nacked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IAsyncBasicConsumer? _consumer;

        public List<ulong> Acks { get; } = [];
        public List<(ulong DeliveryTag, bool Requeue)> Nacks { get; } = [];
        public bool TopologyDeclared { get; private set; }
        public ushort LastPrefetchCount { get; private set; }
        public string? ConsumedQueue { get; private set; }
        public int ConsumeCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool ThrowOnDispose { get; set; }
        public bool FailTopology { get; set; }
        public bool Open = true;

        public Task WaitForConsumeAsync() => _consumeStarted.Task;
        public Task WaitForAckAsync() => _acked.Task;
        public Task WaitForNackAsync() => _nacked.Task;
        public Task WaitForDisposeAsync() => _disposed.Task;

        // Simulates a broker-initiated basic.cancel (queue deleted or management cancel)
        // while the channel itself stays open.
        public Task CancelConsumerAsync()
            => _consumer!.HandleBasicCancelAsync("test-consumer", CancellationToken.None);

        public Task DeliverAsync(
            ulong deliveryTag,
            string routingKey,
            long? outboxId,
            string payload,
            string? aggregateKey = null,
            string? correlationId = null)
        {
            var properties = new BasicProperties();
            var headers = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (outboxId is { } id)
            {
                headers[OutboxHeaders.OutboxMessageId] = Encoding.UTF8.GetBytes(
                    id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            if (aggregateKey is not null)
                headers[OutboxHeaders.OutboxAggregateKey] = Encoding.UTF8.GetBytes(aggregateKey);
            if (correlationId is not null)
                headers[OutboxHeaders.OutboxCorrelationId] = Encoding.UTF8.GetBytes(correlationId);
            if (headers.Count > 0)
                properties.Headers = headers;
            return _consumer!.HandleBasicDeliverAsync(
                "test-consumer", deliveryTag, redelivered: false,
                "pubsoft.outbox", routingKey, properties,
                Encoding.UTF8.GetBytes(payload), CancellationToken.None);
        }

        public int ChannelNumber => 1;
        public ShutdownEventArgs? CloseReason => null;
        public IAsyncBasicConsumer? DefaultConsumer { get; set; }
        public bool IsClosed => !Open;
        public bool IsOpen => Open;
        public string? CurrentQueue => null;
        public TimeSpan ContinuationTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public void Dispose()
        {
            DisposeCount++;
            Open = false;
            _disposed.TrySetResult();
            if (ThrowOnDispose)
                throw new InvalidOperationException("dispose failed");
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public event AsyncEventHandler<BasicAckEventArgs>? BasicAcksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicNackEventArgs>? BasicNacksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicReturnEventArgs>? BasicReturnAsync { add { } remove { } }
        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync { add { } remove { } }
        public event AsyncEventHandler<FlowControlEventArgs>? FlowControlAsync { add { } remove { } }
        public event AsyncEventHandler<ShutdownEventArgs>? ChannelShutdownAsync { add { } remove { } }

        public Task ExchangeDeclareAsync(string exchange, string type, bool durable, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
            => FailTopology
                ? Task.FromException(new InvalidOperationException("topology declare failed"))
                : Task.CompletedTask;

        public Task<QueueDeclareOk> QueueDeclareAsync(string queue, bool durable, bool exclusive, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new QueueDeclareOk(queue, 0, 0));

        public Task QueueBindAsync(string queue, string exchange, string routingKey,
            IDictionary<string, object?>? arguments = null, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            TopologyDeclared = true;
            return Task.CompletedTask;
        }

        public Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global,
            CancellationToken cancellationToken = default)
        {
            LastPrefetchCount = prefetchCount;
            return Task.CompletedTask;
        }

        public Task<string> BasicConsumeAsync(string queue, bool autoAck, string consumerTag,
            bool noLocal, bool exclusive, IDictionary<string, object?>? arguments,
            IAsyncBasicConsumer consumer, CancellationToken cancellationToken = default)
        {
            _consumer = consumer;
            ConsumedQueue = queue;
            ConsumeCount++;
            _consumeStarted.TrySetResult();
            return Task.FromResult("test-consumer");
        }

        public ValueTask BasicAckAsync(ulong deliveryTag, bool multiple,
            CancellationToken cancellationToken = default)
        {
            lock (Acks) Acks.Add(deliveryTag);
            _acked.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue,
            CancellationToken cancellationToken = default)
        {
            lock (Nacks) Nacks.Add((deliveryTag, requeue));
            _nacked.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public Task BasicCancelAsync(string consumerTag, bool noWait = false,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, System.Buffers.ReadOnlySequence<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, System.Buffers.ReadOnlySequence<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader => throw new NotImplementedException();
        public ValueTask<ulong> GetNextPublishSequenceNumberAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask BasicRejectAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        {
            lock (Nacks) Nacks.Add((deliveryTag, requeue));
            _nacked.TrySetResult();
            return ValueTask.CompletedTask;
        }
        public Task<BasicGetResult?> BasicGetAsync(string queue, bool autoAck, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CloseAsync(ShutdownEventArgs reason, bool abort) => throw new NotImplementedException();
        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ExchangeDeclarePassiveAsync(string exchange, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeleteAsync(string exchange, bool ifUnused = false, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeBindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeUnbindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueueDeleteAsync(string queue, bool ifUnused, bool ifEmpty, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueuePurgeAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task QueueUnbindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> MessageCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> ConsumerCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxCommitAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxRollbackAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxSelectAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}

public sealed class AmqpInboxIntegrationTests
{
    private sealed class AmqpFactAttribute : FactAttribute
    {
        public AmqpFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP")))
                Skip = "Set PUBSOFT_AMQP to run AMQP broker integration tests.";
        }
    }

    [AmqpFact]
    public async Task InboxRoundtripAgainstRealBroker()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.test.inbox.{suffix}";
        var queue = $"pubsoft.test.inbox.{suffix}";

        var delivered = new TaskCompletionSource<(string EventType, string Payload)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var inbox = new RecordingInbox();
        var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                BrokerUri = broker,
                Exchange = exchange,
                Queue = queue,
                ConsumerName = "it-consumer",
                ReconnectDelay = TimeSpan.FromMilliseconds(200)
            },
            inbox,
            (eventType, payload, _) =>
            {
                delivered.TrySetResult((eventType, payload));
                return Task.CompletedTask;
            });

        await using var cleanup = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync();
        await using var cleanupChannel = await cleanup.CreateChannelAsync();
        try
        {
            await subscriber.StartAsync(default);
            // subscriber declares exchange/queue/binding itself; give it a beat to subscribe
            await Task.Delay(1500);

            var msg = (OutboxMessage)typeof(OutboxMessage)
                .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null)!
                .Invoke(null);
            foreach (var (n, v) in new (string, object?)[]
            {
                ("Id", PubSoft.Testing.TestIds.Next()), ("EventType", "roundtrip.test"),
                ("PayloadJson", """{"ok":true}"""), ("OccurredAt", DateTimeOffset.UtcNow),
                ("Status", OutboxMessageStatus.Pending), ("AttemptCount", 0), ("MaxAttempts", 3),
            })
                typeof(OutboxMessage).GetProperty(n)!.SetValue(msg, v);

            await using var dispatcher = new AmqpOutboxDispatcher(new AmqpOutboxOptions
            {
                BrokerUri = broker,
                Exchange = exchange,
            });
            await dispatcher.DispatchAsync(msg);

            var result = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal("roundtrip.test", result.EventType);
            Assert.Equal("""{"ok":true}""", result.Payload);
            Assert.Equal(msg.Id, inbox.Calls.Single().Id);
        }
        finally
        {
            await subscriber.StopAsync(default);
            subscriber.Dispose();
            await cleanupChannel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
            await cleanupChannel.ExchangeDeleteAsync(exchange);
        }
    }

    [AmqpFact]
    public async Task PoisonDeliveryConvergesToDeadLetterAtLimit()
    {
        // Audit finding: an always-failing handler nacks requeue forever. The broker-side
        // bound is a quorum queue delivery limit + dead-letter exchange - the library
        // exposes both as declare arguments and this test proves the wire behaviour.
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.test.poison.{suffix}";
        var queue = $"pubsoft.test.poison.{suffix}";
        var dlx = $"pubsoft.test.poison.{suffix}.dlx";
        var dlq = $"pubsoft.test.poison.{suffix}.dlq";

        var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                BrokerUri = broker,
                Exchange = exchange,
                Queue = queue,
                QueueType = "quorum",
                DeliveryLimit = 2,
                DeadLetterExchange = dlx,
                ConsumerName = "poison-consumer",
                ReconnectDelay = TimeSpan.FromMilliseconds(200)
            },
            new RecordingInbox(),
            (_, _, _) => throw new InvalidOperationException("poison payload"),
            new ConsoleLogger());

        await using var cleanup = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync();
        await using var cleanupChannel = await cleanup.CreateChannelAsync();
        try
        {
            // probe: same args the subscriber will pass - validates broker acceptance up front
            var probeArgs = new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-delivery-limit"] = 2,
                ["x-dead-letter-exchange"] = dlx,
            };
            await cleanupChannel.QueueDeclareAsync(
                $"pubsoft.test.probe.{suffix}", durable: true, exclusive: false, autoDelete: false,
                arguments: probeArgs, passive: false, noWait: false);
            await cleanupChannel.QueueDeleteAsync($"pubsoft.test.probe.{suffix}", ifUnused: false, ifEmpty: false);

            // dead-letter topology is host-managed: subscriber only declares its own queue args
            await cleanupChannel.ExchangeDeclareAsync(dlx, RabbitMQ.Client.ExchangeType.Fanout, durable: true, autoDelete: false);
            await cleanupChannel.QueueDeclareAsync(dlq, durable: true, exclusive: false, autoDelete: false);
            await cleanupChannel.QueueBindAsync(dlq, dlx, routingKey: "");

            await subscriber.StartAsync(default);
            await Task.Delay(1500);

            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?>
                {
                    [OutboxHeaders.OutboxMessageId] = Encoding.UTF8.GetBytes("1")
                }
            };
            await cleanupChannel.BasicPublishAsync(exchange, routingKey: "outbox.poison",
                mandatory: false, basicProperties: props,
                body: new ReadOnlyMemory<byte>(System.Text.Encoding.UTF8.GetBytes("""{"poison":true}""")));

            // delivery-limit=2: deliver -> nack -> redeliver -> nack -> broker dead-letters
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            RabbitMQ.Client.BasicGetResult? dead = null;
            while (DateTime.UtcNow < deadline && dead is null)
            {
                await Task.Delay(400);
                dead = await cleanupChannel.BasicGetAsync(dlq, autoAck: true);
            }
            Assert.NotNull(dead);
            Assert.Contains("poison", System.Text.Encoding.UTF8.GetString(dead!.Body.ToArray()));
        }
        finally
        {
            await subscriber.StopAsync(default);
            subscriber.Dispose();
            await cleanupChannel.QueueDeleteAsync(dlq, ifUnused: false, ifEmpty: false);
            await cleanupChannel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
            await cleanupChannel.ExchangeDeleteAsync(dlx);
            await cleanupChannel.ExchangeDeleteAsync(exchange);
        }
    }

    private sealed class ConsoleLogger : Microsoft.Extensions.Logging.ILogger<PubSoft.Messaging.Amqp.AmqpInboxSubscriber>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Console.Error.WriteLine($"[sub] {formatter(state, exception)} {exception?.Message}");
    }

    private sealed class RecordingInbox : IInboxMessageProcessor
    {
        public List<(string Consumer, long Id)> Calls { get; } = [];

        public async Task<bool> ProcessOnceAsync(
            string consumerName, long messageId,
            Func<CancellationToken, Task> handler, CancellationToken cancellationToken = default)
        {
            Calls.Add((consumerName, messageId));
            await handler(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }
}
