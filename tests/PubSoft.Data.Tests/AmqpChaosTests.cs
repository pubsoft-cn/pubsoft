using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using PubSoft.Messaging.Amqp;
using PubSoft.Messaging.Outbox;
using RabbitMQ.Client;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Opt-in real-broker chaos coverage. These tests intentionally kill and restart the
/// dedicated RabbitMQ container named by PUBSOFT_AMQP_CHAOS_CONTAINER; they never run
/// against the shared PUBSOFT_AMQP broker used by the ordinary integration suite.
/// </summary>
public sealed class AmqpChaosTests
{
    private sealed class AmqpChaosFactAttribute : FactAttribute
    {
        public AmqpChaosFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS"))
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS_CONTAINER")))
                Skip = "Run scripts/verify-amqp-chaos.sh to execute real RabbitMQ restart chaos tests.";
        }
    }

    private static OutboxMessage Msg(string eventType, string payloadJson)
    {
        var msg = (OutboxMessage)typeof(OutboxMessage)
            .GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null)!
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

    [AmqpChaosFact]
    public async Task BrokerRestart_Should_Recover_Publisher_Topology_And_Consumer()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS")!;
        var container = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS_CONTAINER")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.chaos.{suffix}";
        var queue = $"pubsoft.chaos.{suffix}";
        var received = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var firstReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var subscriber = new AmqpInboxSubscriber(
            new AmqpInboxOptions
            {
                BrokerUri = broker,
                Exchange = exchange,
                Queue = queue,
                ConsumerName = $"chaos-{suffix}",
                ReconnectDelay = TimeSpan.FromMilliseconds(200),
                ReconnectJitterRatio = 0,
            },
            new SinglePassInbox(),
            (_, payload, _) =>
            {
                received[payload] = 1;
                if (payload.Contains("\"n\":1", StringComparison.Ordinal))
                    firstReceived.TrySetResult();
                if (payload.Contains("\"n\":2", StringComparison.Ordinal))
                    secondReceived.TrySetResult();
                return Task.CompletedTask;
            });

        await using var cleanupConnection = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync();
        await using var cleanupChannel = await cleanupConnection.CreateChannelAsync();
        await using var dispatcher = new AmqpOutboxDispatcher(new AmqpOutboxOptions
        {
            BrokerUri = broker,
            Exchange = exchange,
            PublishTimeout = TimeSpan.FromSeconds(2),
        });

        try
        {
            await subscriber.StartAsync(TestContext.Current.CancellationToken);
            await WaitForTopologyAsync(broker, queue, TestContext.Current.CancellationToken);

            await dispatcher.DispatchAsync(Msg("chaos.test", """{"n":1}"""), TestContext.Current.CancellationToken);
            await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            await DockerAsync(container, "kill");
            await Assert.ThrowsAnyAsync<Exception>(() =>
                dispatcher.DispatchAsync(Msg("chaos.test", """{"n":0}"""), TestContext.Current.CancellationToken));

            await DockerAsync(container, "start");
            await PublishWhenBrokerRecoversAsync(dispatcher, Msg("chaos.test", """{"n":2}"""), TestContext.Current.CancellationToken);
            await secondReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.True(received.ContainsKey("""{"n":1}"""));
            Assert.True(received.ContainsKey("""{"n":2}"""));
            Assert.False(received.ContainsKey("""{"n":0}"""));
        }
        finally
        {
            await subscriber.StopAsync(TestContext.Current.CancellationToken);
            subscriber.Dispose();
            try
            {
                await cleanupChannel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
                await cleanupChannel.ExchangeDeleteAsync(exchange);
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException)
            {
                // Best-effort chaos cleanup: the broker may still be restarting after a failed run.
            }
        }
    }

    private static async Task PublishWhenBrokerRecoversAsync(
        AmqpOutboxDispatcher dispatcher,
        OutboxMessage message,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        while (true)
        {
            try
            {
                await dispatcher.DispatchAsync(message, deadline.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException("The AMQP publisher did not recover within 45 seconds of broker restart.");
            }
            catch (Exception) // pubsoft:exempt PUBSOFT045 "chaos recovery probe — retry until deadline"
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), deadline.Token).ConfigureAwait(false);
            }
        }
    }

    private static async Task WaitForTopologyAsync(string broker, string queue, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            try
            {
                await using var connection = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync(deadline.Token);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token);
                _ = await channel.QueueDeclarePassiveAsync(queue, deadline.Token);
                return;
            }
            catch (Exception) when (!deadline.IsCancellationRequested) // pubsoft:exempt PUBSOFT045 "topology startup probe — retry until deadline"
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), deadline.Token).ConfigureAwait(false);
            }
        }
    }

    private static async Task DockerAsync(string container, string action)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "docker",
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        process.StartInfo.ArgumentList.Add(action);
        process.StartInfo.ArgumentList.Add(container);
        process.Start();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        if (process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            throw new InvalidOperationException($"docker {action} {container} failed: {error}");
        }
    }

    private sealed class SinglePassInbox : IInboxMessageProcessor
    {
        private readonly ConcurrentDictionary<long, byte> _seen = new();

        public async Task<bool> ProcessOnceAsync(
            string consumerName,
            long messageId,
            Func<CancellationToken, Task> handler,
            CancellationToken cancellationToken = default)
        {
            if (!_seen.TryAdd(messageId, 1))
                return false;
            await handler(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }
}
