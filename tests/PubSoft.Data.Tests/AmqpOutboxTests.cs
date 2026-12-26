using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Messaging.Amqp;
using PubSoft.Messaging.Outbox;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AmqpOutboxTests
{
    private static OutboxMessage Msg(string eventType, string payloadJson)
    {
        var msg = (OutboxMessage)typeof(OutboxMessage)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null)!
            .Invoke(null);
        foreach (var (n, v) in new (string, object?)[]
        {
            ("Id", PubSoft.Testing.TestIds.Next()), ("EventType", eventType), ("PayloadJson", payloadJson),
            ("OccurredAt", DateTimeOffset.UtcNow), ("Status", OutboxMessageStatus.Pending),
            ("AttemptCount", 0), ("MaxAttempts", 3),
        })
            typeof(OutboxMessage).GetProperty(n)!.SetValue(msg, v);
        return msg;
    }

    [Fact]
    public void OptionsDefaults()
    {
        var o = new AmqpOutboxOptions();
        Assert.Equal("amqp://guest:guest@localhost:5672/", o.BrokerUri);
        Assert.Equal("pubsoft.outbox", o.Exchange);
        Assert.Equal(ExchangeType.Topic, o.ExchangeType);
        Assert.Equal("outbox.", o.RoutingKeyPrefix);
        Assert.False(o.Mandatory);
        Assert.Equal(1_048_576, o.MaxPayloadBytes);
        Assert.Equal(TimeSpan.FromSeconds(10), o.PublishTimeout);
    }

    [Fact]
    public void CtorValidatesOptions()
    {
        Assert.Throws<ArgumentException>(() => new AmqpOutboxDispatcher(new AmqpOutboxOptions { BrokerUri = "" }));
        Assert.Throws<ArgumentException>(() => new AmqpOutboxDispatcher(new AmqpOutboxOptions { BrokerUri = "http://x" }));
        Assert.Throws<ArgumentException>(() => new AmqpOutboxDispatcher(new AmqpOutboxOptions { Exchange = " " }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmqpOutboxDispatcher(new AmqpOutboxOptions { MaxPayloadBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmqpOutboxDispatcher(new AmqpOutboxOptions { PublishTimeout = TimeSpan.Zero }));
    }

    [Fact]
    public async Task ServiceRegistrationWiresDispatcher()
    {
        var s = new ServiceCollection();
        s.AddPubSoftAmqpOutboxDispatcher(o => o.BrokerUri = "amqp://guest:guest@b:5672/");
        await using var sp = s.BuildServiceProvider();
        Assert.IsType<AmqpOutboxDispatcher>(sp.GetRequiredService<IOutboxDispatcher>());
    }

    [Fact]
    public async Task DispatchPublishesRoutingKeyHeadersAndPersistentFlag()
    {
        var channel = new FakeChannel();
        await using var d = DispatcherFor(channel, new AmqpOutboxOptions { RoutingKeyPrefix = "ext." });
        var msg = Msg("order.created", """{"id":7}""");
        typeof(OutboxMessage).GetProperty("AggregateKey")!.SetValue(msg, "order-7");
        typeof(OutboxMessage).GetProperty("CorrelationId")!.SetValue(msg, "trace-1");

        await d.DispatchAsync(msg, TestContext.Current.CancellationToken);

        Assert.Equal("ext.order.created", channel.LastRoutingKey);
        Assert.Equal("pubsoft.outbox", channel.LastExchange);
        Assert.False(channel.LastMandatory);
        Assert.True(channel.LastPersistent);
        var headers = channel.LastHeaders!;
        Assert.Equal(msg.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), headers[OutboxHeaders.OutboxMessageId]);
        Assert.Equal("order-7", headers[OutboxHeaders.OutboxAggregateKey]);
        Assert.Equal("trace-1", headers[OutboxHeaders.OutboxCorrelationId]);
        Assert.Equal("trace-1", channel.LastCorrelationId);
        Assert.Equal("""{"id":7}""", System.Text.Encoding.UTF8.GetString(channel.LastBody.ToArray()));
        Assert.True(channel.ExchangeDeclared);
        Assert.True(channel.ExchangeDeclareDurable);
    }

    [Fact]
    public async Task UnroutableReturnFailsDispatchForRetry()
    {
        var channel = new FakeChannel { ReturnPublishedMessages = true };
        await using var d = DispatcherFor(channel, new AmqpOutboxOptions { Mandatory = true });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken));
        Assert.Contains("unroutable", ex.Message);
    }

    [Fact]
    public async Task UnroutableWithDefaultPostureIsAcceptedSilently()
    {
        // pub-sub broadcast semantics: zero subscribers is a normal state, not a misconfiguration.
        // the broker drops the event without a return for non-mandatory publishes, so the dispatch
        // succeeds - the event was published to whoever cares, and nobody does yet.
        var channel = new FakeChannel { ReturnPublishedMessages = true };
        await using var d = DispatcherFor(channel);

        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);

        Assert.True(channel.Published);
        Assert.False(channel.LastMandatory);
    }

    [Fact]
    public async Task OversizePayloadRejectedBeforePublish()
    {
        var channel = new FakeChannel();
        await using var d = DispatcherFor(channel, new AmqpOutboxOptions { MaxPayloadBytes = 8 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", new string('x', 64)), TestContext.Current.CancellationToken));
        Assert.False(channel.Published);
    }

    [Fact]
    public async Task ClosedChannelReplacementDisposesPreviousChannel()
    {
        var first = new FakeChannel();
        var second = new FakeChannel();
        var (connection, state) = CreateConnection(first, second);
        await using var d = new AmqpOutboxDispatcher(
            new AmqpOutboxOptions(), null, _ => Task.FromResult(connection));

        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        first.Open = false; // channel died alone; the connection is still open
        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);

        Assert.Equal(1, first.DisposeCount);
        Assert.True(second.Published);
        Assert.Equal(2, state.CreateChannelCount);
    }

    [Fact]
    public async Task ExchangeDeclareFailureDisposesRolledBackChannel()
    {
        var failing = new FakeChannel { FailExchangeDeclare = true };
        var healthy = new FakeChannel();
        var first = CreateConnection(failing);
        var second = CreateConnection(healthy);
        var connections = new Queue<IConnection>([first.Connection, second.Connection]);
        await using var d = new AmqpOutboxDispatcher(
            new AmqpOutboxOptions(), null, _ => Task.FromResult(connections.Dequeue()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken));

        Assert.Equal(1, failing.DisposeCount);
        Assert.Equal(1, first.State.DisposeCount);

        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        Assert.True(healthy.Published);
    }

    [Fact]
    public async Task ClosedConnectionIsLeftToAutomaticRecovery()
    {
        var channel = new FakeChannel();
        var (connection, state) = CreateConnection(channel);
        var factoryCalls = 0;
        await using var d = new AmqpOutboxDispatcher(
            new AmqpOutboxOptions(), null, _ =>
            {
                factoryCalls++;
                return Task.FromResult(connection);
            });

        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        channel.Open = false;
        state.Open = false;

        // connection down: nothing is rebuilt -- automatic recovery owns healing,
        // the publish simply fails fast so the outbox retries later
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken));
        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(0, channel.DisposeCount);

        // recovery heals the same connection/channel instances in place
        state.Open = true;
        channel.Open = true;
        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.True(channel.Published);
    }

    [Fact]
    public async Task SocketOpenDuringRecoveryIsNotMisclassifiedAsIndependentChannelDeath()
    {
        var channel = new FakeChannel();
        var (connection, state) = CreateConnection(channel);
        await using var d = new AmqpOutboxDispatcher(
            new AmqpOutboxOptions(), null, _ => Task.FromResult(connection));

        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        Assert.Equal(1, state.CreateChannelCount);

        // connection drops: both instances close and the recovery event fires
        await state.RaiseConnectionShutdownAsync();

        // The socket reopens before topology/channel recovery finishes. The channel is still
        // closed but this is the recovery window, not an independent channel death: the publish
        // must fail fast against the same instances without any manual rebuild.
        state.Open = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken));
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(0, channel.DisposeCount);

        // recovery completes: the same channel instance heals in place and publishes flow again
        channel.Open = true;
        await state.RaiseRecoverySucceededAsync();
        await d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken);
        Assert.Equal(1, state.CreateChannelCount);
        Assert.Equal(2, channel.PublishCount);
    }

    [Fact]
    public async Task ChannelCreationFailureDisposesNewConnection()
    {
        var connection = CreateConnection(new FakeChannel());
        connection.State.FailCreateChannel = true;
        await using var d = new AmqpOutboxDispatcher(
            new AmqpOutboxOptions(), null, _ => Task.FromResult(connection.Connection));

        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}"), TestContext.Current.CancellationToken));

        Assert.Equal(1, connection.State.DisposeCount);
    }

    private static AmqpOutboxDispatcher DispatcherFor(FakeChannel channel, AmqpOutboxOptions? options = null)
    {
        var (connection, _) = CreateConnection(channel);
        return new AmqpOutboxDispatcher(options ?? new AmqpOutboxOptions(), null, _ => Task.FromResult(connection));
    }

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

    private sealed class FakeChannel : IChannel
    {
        public bool Published;
        public int PublishCount;
        public bool ReturnPublishedMessages;
        public string? LastExchange;
        public string? LastRoutingKey;
        public bool LastMandatory;
        public bool LastPersistent;
        public string? LastCorrelationId;
        public IDictionary<string, object?>? LastHeaders;
        public ReadOnlyMemory<byte> LastBody;
        public bool ExchangeDeclared;
        public bool ExchangeDeclareDurable;
        public bool FailExchangeDeclare;
        public int DisposeCount;
        public bool Open = true;
        private AsyncEventHandler<BasicReturnEventArgs>? _returnHandler;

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
        }

        public event AsyncEventHandler<BasicAckEventArgs>? BasicAcksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicNackEventArgs>? BasicNacksAsync { add { } remove { } }
        public event AsyncEventHandler<BasicReturnEventArgs>? BasicReturnAsync
        {
            add => _returnHandler += value;
            remove => _returnHandler -= value;
        }
        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync { add { } remove { } }
        public event AsyncEventHandler<FlowControlEventArgs>? FlowControlAsync { add { } remove { } }
        public event AsyncEventHandler<ShutdownEventArgs>? ChannelShutdownAsync { add { } remove { } }

        public Task ExchangeDeclareAsync(string exchange, string type, bool durable, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            if (FailExchangeDeclare)
                return Task.FromException(new InvalidOperationException("exchange declare failed"));
            ExchangeDeclared = true;
            ExchangeDeclareDurable = durable;
            return Task.CompletedTask;
        }

        public async ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            if (!Open)
                throw new InvalidOperationException("channel is closed");
            Published = true;
            PublishCount++;
            LastExchange = exchange;
            LastRoutingKey = routingKey;
            LastMandatory = mandatory;
            LastHeaders = basicProperties.Headers;
            LastBody = body;
            LastCorrelationId = basicProperties.CorrelationId;
            LastPersistent = basicProperties.Persistent;
            if (ReturnPublishedMessages && mandatory && _returnHandler is { } handler)
            {
                var args = new BasicReturnEventArgs(
                    312, "NO_ROUTE", exchange, routingKey, basicProperties, body);
                foreach (var d in handler.GetInvocationList())
                    await ((AsyncEventHandler<BasicReturnEventArgs>)d)(this, args);
            }
        }

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
            => throw new NotImplementedException();

        public async ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
            => await BasicPublishAsync(exchange, routingKey, mandatory, basicProperties, body, cancellationToken).ConfigureAwait(false);

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, ReadOnlyMemory<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
            => throw new NotImplementedException();

        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory,
            TProperties basicProperties, System.Buffers.ReadOnlySequence<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
            => throw new NotImplementedException();

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory,
            TProperties basicProperties, System.Buffers.ReadOnlySequence<byte> body, IDisposable? publishActivity, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
            => throw new NotImplementedException();

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public ValueTask<ulong> GetNextPublishSequenceNumberAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> BasicConsumeAsync(string queue, bool autoAck, string consumerTag, bool noLocal, bool exclusive, IDictionary<string, object?>? arguments, IAsyncBasicConsumer consumer, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BasicGetResult?> BasicGetAsync(string queue, bool autoAck, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask BasicRejectAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CloseAsync(ShutdownEventArgs reason, bool abort) => throw new NotImplementedException();
        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeclarePassiveAsync(string exchange, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeDeleteAsync(string exchange, bool ifUnused = false, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeBindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ExchangeUnbindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<QueueDeclareOk> QueueDeclareAsync(string queue, bool durable, bool exclusive, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueueDeleteAsync(string queue, bool ifUnused, bool ifEmpty, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> QueuePurgeAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task QueueBindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task QueueUnbindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> MessageCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<uint> ConsumerCountAsync(string queue, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxCommitAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxRollbackAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task TxSelectAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}

public sealed class AmqpOutboxIntegrationTests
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

    private static OutboxMessage Msg(string eventType, string payloadJson)
    {
        var msg = (OutboxMessage)typeof(OutboxMessage)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null)!
            .Invoke(null);
        foreach (var (n, v) in new (string, object?)[]
        {
            ("Id", PubSoft.Testing.TestIds.Next()), ("EventType", eventType), ("PayloadJson", payloadJson),
            ("OccurredAt", DateTimeOffset.UtcNow), ("Status", OutboxMessageStatus.Pending),
            ("AttemptCount", 0), ("MaxAttempts", 3),
        })
            typeof(OutboxMessage).GetProperty(n)!.SetValue(msg, v);
        return msg;
    }

    [AmqpFact]
    public async Task RoundtripAgainstRealBroker()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP")!;
        var exchange = "pubsoft.test.outbox";
        var queue = "pubsoft.test.q";
        var routingKey = "outbox.roundtrip.test";

        var factory = new ConnectionFactory { Uri = new Uri(broker) };
        await using var conn = await factory.CreateConnectionAsync();
        await using var setup = await conn.CreateChannelAsync();
        // exchange args must match the dispatcher's own declare (durable topic, no auto-delete).
        await setup.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        // RabbitMQ 4 rejects transient non-exclusive queues -- declare durable and clean up explicitly.
        await setup.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
        await setup.QueueBindAsync(queue, exchange, routingKey);
        try
        {
            await using var d = new AmqpOutboxDispatcher(new AmqpOutboxOptions
            {
                BrokerUri = broker,
                Exchange = exchange,
                RoutingKeyPrefix = "outbox.",
            });
            var msg = Msg("roundtrip.test", """{"ok":true}""");
            await d.DispatchAsync(msg); // throws unless the broker confirms

            var result = await setup.BasicGetAsync(queue, autoAck: true);
            Assert.NotNull(result);
            Assert.Equal("""{"ok":true}""", System.Text.Encoding.UTF8.GetString(result!.Body.ToArray()));
            // AMQP longstr header values surface as byte[] on the client.
            Assert.Equal(msg.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                System.Text.Encoding.UTF8.GetString((byte[])result.BasicProperties.Headers![OutboxHeaders.OutboxMessageId]!));
        }
        finally
        {
            await setup.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
            await setup.ExchangeDeleteAsync(exchange);
        }
    }

    [AmqpFact]
    public async Task UnroutableAgainstRealBrokerFailsDispatch()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP")!;
        await using var d = new AmqpOutboxDispatcher(new AmqpOutboxOptions
        {
            BrokerUri = broker,
            Exchange = "pubsoft.test.unbound",
            RoutingKeyPrefix = "no.bound.queue.",
            Mandatory = true,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(Msg("e", "{}")));
    }

    [AmqpFact]
    public async Task UnboundRoutingKeyWithDefaultPostureSucceedsAgainstRealBroker()
    {
        // the end-state the flipped default exists for: an event type with no subscribers yet
        // publishes cleanly instead of burning the retry budget into dead letters
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP")!;
        await using var d = new AmqpOutboxDispatcher(new AmqpOutboxOptions
        {
            BrokerUri = broker,
            Exchange = "pubsoft.test.unbound.default",
            RoutingKeyPrefix = "no.bound.queue.",
        });
        await d.DispatchAsync(Msg("e", "{}"));
    }
}
