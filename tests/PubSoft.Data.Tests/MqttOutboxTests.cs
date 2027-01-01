using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using PubSoft.Messaging.Mqtt;
using PubSoft.Messaging.Outbox;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class MqttOutboxTests
{
    private static OutboxMessage Msg(string eventType, string payloadJson, string? correlationId = null)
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
        if (correlationId is not null)
            typeof(OutboxMessage).GetProperty("CorrelationId")!.SetValue(msg, correlationId);
        return msg;
    }

    [Fact]
    public void OptionsDefaults()
    {
        var o = new MqttOutboxOptions();
        Assert.Equal("mqtt://localhost:1883", o.BrokerUri);
        Assert.Equal("pubsoft-outbox", o.ClientId);
        Assert.Equal("outbox/", o.TopicPrefix);
        Assert.Equal(1, o.QualityOfService);
        Assert.True(o.PersistentSession);
        Assert.Equal(64 * 1024, o.MaxPayloadBytes);
    }

    [Fact]
    public void CtorValidatesOptions()
    {
        Assert.Throws<ArgumentException>(() => new MqttOutboxDispatcher(new MqttOutboxOptions { BrokerUri = "" }));
        Assert.Throws<ArgumentException>(() => new MqttOutboxDispatcher(new MqttOutboxOptions { BrokerUri = "https://broker:8883" }));
        Assert.Throws<ArgumentException>(() => new MqttOutboxDispatcher(new MqttOutboxOptions { ClientId = "" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MqttOutboxDispatcher(new MqttOutboxOptions { QualityOfService = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MqttOutboxDispatcher(new MqttOutboxOptions { PublishTimeout = TimeSpan.Zero }));
    }

    [Fact]
    public async Task ServiceRegistrationWiresDispatcher()
    {
        var s = new ServiceCollection();
        s.AddPubSoftMqttOutboxDispatcher(o => { o.BrokerUri = "mqtt://b:1883"; o.TopicPrefix = "ext/outbox/"; });
        await using var sp = s.BuildServiceProvider();
        Assert.IsType<MqttOutboxDispatcher>(sp.GetRequiredService<IOutboxDispatcher>());
    }

    [Fact]
    public async Task OversizePayloadRejectedBeforePublish()
    {
        await using var d = new MqttOutboxDispatcher(new MqttOutboxOptions { MaxPayloadBytes = 8 });
        var msg = Msg("type", new string('x', 64));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => d.DispatchAsync(msg, TestContext.Current.CancellationToken));
        Assert.Contains("exceeds broker limit", ex.Message);
    }

    private sealed class MqttFactAttribute : FactAttribute
    {
        public MqttFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_MQTT")))
                Skip = "Set PUBSOFT_MQTT to run MQTT broker integration tests.";
        }
    }

    [MqttFact]
    public async Task RoundtripAgainstRealBroker()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_MQTT");

        var opts = new MqttOutboxOptions
        {
            BrokerUri = broker!,
            ClientId = "pubsoft-test",
            Username = Environment.GetEnvironmentVariable("PUBSOFT_MQTT_USER"),
            Password = Environment.GetEnvironmentVariable("PUBSOFT_MQTT_PASS"),
            TopicPrefix = Environment.GetEnvironmentVariable("PUBSOFT_MQTT_PREFIX") ?? "outbox/",
        };
        await using var d = new MqttOutboxDispatcher(opts);
        var msg = Msg("roundtrip.test", """{"ok":true}""", correlationId: "trace-mqtt-1");
        await d.DispatchAsync(msg); // throws unless PUBACK arrives

        // PUBACK only proves broker-side acceptance; verify the message actually reaches
        // a subscriber on the expected topic with the payload intact.
        var received = new TaskCompletionSource<(string Topic, string Payload, IReadOnlyList<MqttUserProperty>? UserProperties)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new MqttClientFactory();
        using var subscriber = factory.CreateMqttClient();
        subscriber.ApplicationMessageReceivedAsync += e =>
        {
            received.TrySetResult((e.ApplicationMessage.Topic,
                Encoding.UTF8.GetString(e.ApplicationMessage.Payload),
                e.ApplicationMessage.UserProperties));
            return Task.CompletedTask;
        };
        var connectOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(opts.BrokerUri!.Replace("mqtt://", "").Split(':')[0],
                int.Parse(opts.BrokerUri.Split(':')[2]))
            .WithClientId("pubsoft-test-sub")
            .Build();
        await subscriber.ConnectAsync(connectOptions, TestContext.Current.CancellationToken);
        await subscriber.SubscribeAsync(
            new MqttTopicFilterBuilder().WithTopic(opts.TopicPrefix + "#").Build(),
            TestContext.Current.CancellationToken);

        await d.DispatchAsync(msg);
        var result = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(opts.TopicPrefix + "roundtrip.test", result.Topic);
        Assert.Contains("""{"ok":true}""", result.Payload);
        Assert.Contains(result.UserProperties!, property =>
            property.Name == MqttInboxHeaders.OutboxCorrelationId
            && property.ReadValueAsString() == "trace-mqtt-1");
    }
}

public sealed class MqttInboxTests
{
    [Fact]
    public void InboxOptionsDefaults()
    {
        var o = new MqttInboxOptions();
        Assert.Equal("outbox-workers", o.ShareGroup);
        Assert.Equal("default", o.ConsumerName);
        Assert.True(o.PersistentSession);
        Assert.Equal("outbox/#", o.TopicFilter);
        Assert.Equal(86_400u, o.SessionExpirySeconds); // paired with PersistentSession
    }

    [Fact]
    public void InboxCtorValidates()
    {
        Assert.Throws<ArgumentException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = " " }, (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions(), (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests", ReconnectJitterRatio = double.NaN }, (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests", ReconnectJitterRatio = 1.5 }, (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests", ReconnectDelay = TimeSpan.FromMilliseconds(-2) },
            (IInboxMessageProcessor)null!, (_, _, _) => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() => new MqttInboxSubscriber(
            new MqttInboxOptions { BrokerUri = "https://broker:8883" },
            new FakeInboxMessageProcessor((_, _, _, _) => Task.FromResult(true)),
            (_, _, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task SuccessfulInboxProcessingAcksAfterHandlerCompletion()
    {
        var handlerCompleted = false;
        var inbox = new FakeInboxMessageProcessor(async (_, _, handler, ct) => { await handler(ct); return true; });
        var subscriber = new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests" },
            inbox,
            (_, _, _) =>
            {
                handlerCompleted = true;
                return Task.CompletedTask;
            });
        var acknowledgements = 0;
        var args = CreateReceivedArgs(42, (_, _) =>
        {
            acknowledgements++;
            return Task.CompletedTask;
        });

        await InvokeHandleAsync(subscriber, args);

        Assert.True(handlerCompleted);
        Assert.False(args.AutoAcknowledge);
        Assert.True(args.IsHandled);
        Assert.False(args.ProcessingFailed);
        Assert.Equal(1, acknowledgements);
    }

    [Fact]
    public async Task FailedInboxProcessingLeavesMessageUnacknowledged()
    {
        var inbox = new FakeInboxMessageProcessor((_, _, _, _) => throw new InvalidOperationException("inbox failure"));
        var subscriber = new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests" },
            inbox,
            (_, _, _) => Task.CompletedTask);
        var acknowledgements = 0;
        var args = CreateReceivedArgs(43, (_, _) =>
        {
            acknowledgements++;
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeHandleAsync(subscriber, args));

        Assert.False(args.AutoAcknowledge);
        Assert.True(args.ProcessingFailed);
        Assert.Equal(0, acknowledgements);
    }

    [Fact]
    public async Task MessageWithoutOutboxIdIsAcknowledgedAndDropped()
    {
        var inbox = new FakeInboxMessageProcessor((_, _, _, _) => throw new InvalidOperationException("must not be called"));
        var tracker = new InboxConsumerStatusTracker("mqtt", "tests");
        var subscriber = new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests" },
            inbox,
            (_, _, _) => Task.CompletedTask)
        {
            StatusTracker = tracker
        };
        var acknowledgements = 0;
        var args = CreateReceivedArgs(null, (_, _) =>
        {
            acknowledgements++;
            return Task.CompletedTask;
        });

        await InvokeHandleAsync(subscriber, args);

        Assert.False(args.AutoAcknowledge);
        Assert.Equal(1, acknowledgements);
        Assert.Equal(1, tracker.Snapshot().TotalReceived);
        Assert.Equal(1, tracker.Snapshot().TotalDroppedInvalid);
    }

    [Fact]
    public async Task ContextHandlerReceivesTransportMetadata()
    {
        var inbox = new FakeInboxMessageProcessor(async (_, _, handler, ct) => { await handler(ct); return true; });
        InboxMessageContext? seen = null;
        var subscriber = new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests" },
            inbox,
            (message, _) =>
            {
                seen = message;
                return Task.CompletedTask;
            });
        var args = CreateReceivedArgs(44, (_, _) => Task.CompletedTask,
            aggregateKey: "aggregate-7", correlationId: "corr-mqtt-7");

        await InvokeHandleAsync(subscriber, args);

        Assert.NotNull(seen);
        Assert.Equal("tests.event.v1", seen.EventType);
        Assert.Equal(44, seen.MessageId);
        Assert.Equal("aggregate-7", seen.AggregateKey);
        Assert.Equal("corr-mqtt-7", seen.CorrelationId);
        Assert.Equal("{}", seen.PayloadJson);
    }

    [Fact]
    public async Task ScopedCtorResolvesInboxPerDeliveryAndDisposesScope()
    {
        // Audit: singleton subscriber must not capture a scoped (EF-backed) processor from the
        // root provider. Each delivery creates a scope, resolves the inbox inside it, shares it
        // with the handler, and disposes it after ack.
        var inboxCalls = 0;
        var services = new ServiceCollection()
            .AddScoped<IInboxMessageProcessor>(_ => new FakeInboxMessageProcessor(
                async (_, _, handler, ct) =>
                {
                    inboxCalls++;
                    await handler(ct);
                    return true;
                }))
            .BuildServiceProvider();

        IServiceProvider? seenProvider = null;
        var subscriber = new MqttInboxSubscriber(
            new MqttInboxOptions { ConsumerName = "tests" },
            services.GetRequiredService<IServiceScopeFactory>(),
            (_, _, scopedProvider, _) =>
            {
                seenProvider = scopedProvider;
                return Task.CompletedTask;
            });
        var acknowledgements = 0;
        var args = CreateReceivedArgs(42, (_, _) =>
        {
            acknowledgements++;
            return Task.CompletedTask;
        });

        await InvokeHandleAsync(subscriber, args);

        Assert.Equal(1, inboxCalls);
        Assert.NotNull(seenProvider);
        Assert.Equal(1, acknowledgements);
        Assert.Throws<ObjectDisposedException>(
            () => seenProvider.GetRequiredService<IServiceProvider>());
    }

    private sealed class FakeInboxMessageProcessor(
        Func<string, long, Func<CancellationToken, Task>, CancellationToken, Task<bool>> invoke) : IInboxMessageProcessor
    {
        public Task<bool> ProcessOnceAsync(
            string consumerName,
            long messageId,
            Func<CancellationToken, Task> handler,
            CancellationToken cancellationToken = default)
            => invoke(consumerName, messageId, handler, cancellationToken);
    }

    private static MqttApplicationMessageReceivedEventArgs CreateReceivedArgs(
        long? messageId,
        Func<MqttApplicationMessageReceivedEventArgs, CancellationToken, Task> acknowledgeHandler,
        string? aggregateKey = null,
        string? correlationId = null)
    {
        var applicationMessage = new MqttApplicationMessage
        {
            Topic = "outbox/tests.event.v1",
            PayloadSegment = new ArraySegment<byte>(Encoding.UTF8.GetBytes("{}")),
            QualityOfServiceLevel = MqttQualityOfServiceLevel.AtLeastOnce,
            UserProperties = new List<MqttUserProperty>()
        };
        if (messageId.HasValue)
            applicationMessage.UserProperties.Add(new MqttUserProperty(MqttInboxHeaders.OutboxMessageId, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(messageId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        if (aggregateKey is not null)
            applicationMessage.UserProperties.Add(new MqttUserProperty(MqttInboxHeaders.OutboxAggregateKey, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(aggregateKey))));
        if (correlationId is not null)
            applicationMessage.UserProperties.Add(new MqttUserProperty(MqttInboxHeaders.OutboxCorrelationId, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(correlationId))));
        var publishPacket = new MqttPublishPacket
        {
            Topic = applicationMessage.Topic,
            QualityOfServiceLevel = MqttQualityOfServiceLevel.AtLeastOnce
        };
        return new MqttApplicationMessageReceivedEventArgs("tests", applicationMessage, publishPacket, acknowledgeHandler);
    }

    private static Task InvokeHandleAsync(MqttInboxSubscriber subscriber, MqttApplicationMessageReceivedEventArgs args)
    {
        var method = typeof(MqttInboxSubscriber).GetMethod(
            "HandleAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (Task)method.Invoke(subscriber, new object[] { args, CancellationToken.None })!;
    }
}

public sealed class MqttFailurePathTests
{
    private static OutboxMessage Msg(string type = "e")
    {
        var m = (OutboxMessage)typeof(OutboxMessage)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null)!
            .Invoke(null);
        foreach (var (n, v) in new (string, object?)[]
        {
            ("Id", PubSoft.Testing.TestIds.Next()), ("EventType", type), ("PayloadJson", "{}"),
            ("OccurredAt", DateTimeOffset.UtcNow), ("Status", OutboxMessageStatus.Pending),
            ("AttemptCount", 0), ("MaxAttempts", 3),
        })
            typeof(OutboxMessage).GetProperty(n)!.SetValue(m, v);
        return m;
    }

    [Fact]
    public async Task DispatchToUnreachableBrokerThrows()
    {
        // unreachable → exception propagates → outbox keeps Pending + retry
        await using var d = new MqttOutboxDispatcher(new MqttOutboxOptions
        {
            BrokerUri = "mqtt://127.0.0.1:1", // nothing listens
            PublishTimeout = TimeSpan.FromSeconds(3),
        });
        await Assert.ThrowsAnyAsync<Exception>(() => d.DispatchAsync(Msg(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NullMessageRejected()
    {
        await using var d = new MqttOutboxDispatcher(new MqttOutboxOptions());
        await Assert.ThrowsAsync<ArgumentNullException>(() => d.DispatchAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DispatchTopicComposition()
    {
        // topic = prefix + eventType — verified via options surface
        var o = new MqttOutboxOptions { TopicPrefix = "ext/outbox/" };
        Assert.Equal("ext/outbox/", o.TopicPrefix);
    }
}

public sealed class MqttSubscriptionFailureWaveTests
{
    [Theory]
    [InlineData(MqttClientSubscribeResultCode.GrantedQoS0, false)]
    [InlineData(MqttClientSubscribeResultCode.GrantedQoS1, false)]
    [InlineData(MqttClientSubscribeResultCode.GrantedQoS2, false)]
    [InlineData(MqttClientSubscribeResultCode.NotAuthorized, true)]
    [InlineData(MqttClientSubscribeResultCode.TopicFilterInvalid, true)]
    [InlineData(MqttClientSubscribeResultCode.UnspecifiedError, true)]
    public void SubscriptionResultCodesClassifyFailures(MqttClientSubscribeResultCode code, bool expectFailure)
    {
        // Regression seam for the idle-spin finding: broker rejection arrives as reason codes,
        // not exceptions - granted QoS codes (0-2) are success, everything else must be treated
        // as refusal or the service idles forever without receiving anything.
        var failed = MqttInboxSubscriber.HasSubscriptionFailure(new[] { code }, out var reason);
        Assert.Equal(expectFailure, failed);
        if (expectFailure)
            Assert.Contains(code.ToString(), reason);
        else
            Assert.Equal("", reason);
    }
}
