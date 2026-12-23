using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Amqp;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using RabbitMQ.Client;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Opt-in real-broker chaos coverage. These tests intentionally kill/restart the
/// dedicated RabbitMQ container named by PUBSOFT_AMQP_CHAOS_CONTAINER and reset,
/// partition, delay, or blackhole proxied TCP traffic; they never run against the
/// shared PUBSOFT_AMQP broker used by the ordinary integration suite.
/// </summary>
public sealed class AmqpChaosTests
{
    private sealed class AmqpChaosFactAttribute : FactAttribute
    {
        public AmqpChaosFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS"))
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS_CONTAINER"))
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_TOXIPROXY")))
                Skip = "Run scripts/verify-amqp-chaos.sh to execute real RabbitMQ broker/network chaos tests.";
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
    public Task BrokerRestart_Should_Recover_Publisher_Topology_And_Consumer()
    {
        var container = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS_CONTAINER")!;
        return RunRecoveryChaosAsync(
            "restart",
            () => DockerAsync(container, "kill"),
            () => DockerAsync(container, "start"));
    }

    [AmqpChaosFact]
    public Task TcpResetThroughProxy_Should_Recover_Without_Broker_Restart()
        => RunRecoveryChaosAsync("reset", AddResetPeerToxicAsync, RemoveResetPeerToxicAsync);

    [AmqpChaosFact]
    public Task ProxyPartition_Should_Recover_When_Proxy_Is_Reenabled()
        => RunRecoveryChaosAsync(
            "partition",
            () => SetProxyEnabledAsync(false),
            () => SetProxyEnabledAsync(true));

    [AmqpChaosFact]
    public async Task LatencyThroughProxy_Should_Preserve_Confirmed_Publish_And_Consume()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.chaos.latency.{suffix}";
        var queue = $"pubsoft.chaos.latency.{suffix}";
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var subscriber = new AmqpInboxSubscriber(
            ChaosInboxOptions(broker, exchange, queue, $"chaos-latency-{suffix}"),
            new SinglePassInbox(),
            (_, payload, _) =>
            {
                if (payload.Contains("\"n\":1", StringComparison.Ordinal))
                    received.TrySetResult();
                return Task.CompletedTask;
            });

        await using var cleanupConnection = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync();
        await using var cleanupChannel = await cleanupConnection.CreateChannelAsync();
        await using var dispatcher = ChaosDispatcher(broker, exchange);

        try
        {
            await subscriber.StartAsync(TestContext.Current.CancellationToken);
            await WaitForTopologyAsync(broker, queue, TestContext.Current.CancellationToken);

            try
            {
                await AddLatencyToxicsAsync();
                var message = Msg("chaos.latency", """{"n":1}""");
                var started = Stopwatch.GetTimestamp();
                await dispatcher.DispatchAsync(message, TestContext.Current.CancellationToken);
                var publishElapsed = Stopwatch.GetElapsedTime(started);
                Assert.True(
                    publishElapsed >= TimeSpan.FromMilliseconds(150),
                    $"Expected the symmetric latency toxics to delay the publish confirm; actual {publishElapsed.TotalMilliseconds}ms.");
                await received.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            }
            finally
            {
                await RemoveLatencyToxicsAsync();
            }
        }
        finally
        {
            await subscriber.StopAsync(TestContext.Current.CancellationToken);
            subscriber.Dispose();
            await CleanupTopologyAsync(cleanupChannel, queue, exchange);
        }
    }

    [AmqpChaosFact]
    public async Task ConfirmBlackhole_Should_Preserve_InboxDedup_When_Publish_Is_Retried()
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS")!;
        var container = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS_CONTAINER")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.chaos.blackhole.{suffix}";
        var queue = $"pubsoft.chaos.blackhole.{suffix}";
        var baselineReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCalls = 0;
        var inboxDatabase = $"chaos-inbox-{suffix}";
        var inboxConnectionString = $"Data Source={inboxDatabase};Mode=Memory;Cache=Shared";
        await using var inboxKeeper = new SqliteConnection(inboxConnectionString);
        await inboxKeeper.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<ChaosInboxDbContext>(options => options.UseSqlite(inboxConnectionString));
        services.AddSingleton<InboxDeliveryProbe>();
        services.AddScoped(sp => new EfCoreInboxMessageProcessor<ChaosInboxDbContext>(
            sp.GetRequiredService<ChaosInboxDbContext>()));
        services.AddScoped<IInboxMessageProcessor>(sp => new CountingInboxMessageProcessor(
            sp.GetRequiredService<EfCoreInboxMessageProcessor<ChaosInboxDbContext>>(),
            sp.GetRequiredService<InboxDeliveryProbe>()));
        await using var serviceProvider = services.BuildServiceProvider();
        await using (var setupScope = serviceProvider.CreateAsyncScope())
        {
            var setupDb = setupScope.ServiceProvider.GetRequiredService<ChaosInboxDbContext>();
            await setupDb.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }
        var inboxProbe = serviceProvider.GetRequiredService<InboxDeliveryProbe>();

        var subscriberOptions = ChaosInboxOptions(broker, exchange, queue, $"chaos-blackhole-{suffix}");
        subscriberOptions.PrefetchCount = 1;
        var subscriber = new AmqpInboxSubscriber(
            subscriberOptions,
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            (_, payload, _, _) =>
            {
                if (payload.Contains("\"n\":0", StringComparison.Ordinal))
                    baselineReceived.TrySetResult();
                if (payload.Contains("\"n\":1", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref handlerCalls);
                    firstReceived.TrySetResult();
                }
                return Task.CompletedTask;
            });

        await using var cleanupConnection = await new ConnectionFactory { Uri = new Uri(broker) }.CreateConnectionAsync();
        await using var cleanupChannel = await cleanupConnection.CreateChannelAsync();
        await using var dispatcher = ChaosDispatcher(broker, exchange);

        try
        {
            await subscriber.StartAsync(TestContext.Current.CancellationToken);
            await WaitForTopologyAsync(broker, queue, TestContext.Current.CancellationToken);
            await dispatcher.DispatchAsync(Msg("chaos.blackhole", """{"n":0}"""), TestContext.Current.CancellationToken);
            await baselineReceived.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            var message = Msg("chaos.blackhole", """{"n":1}""");

            try
            {
                await AddConfirmBlackholeToxicAsync();
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    dispatcher.DispatchAsync(message, TestContext.Current.CancellationToken));
                await WaitForQueueMessagesAsync(container, queue, expectedMessages: 1, TimeSpan.FromSeconds(5));
            }
            finally
            {
                await RemoveConfirmBlackholeToxicAsync();
            }

            // The first publish was accepted by the broker but its confirm was blackholed.
            // Retrying the same outbox row therefore creates a second broker copy; the real
            // end-to-end EF-backed inbox contract must collapse both copies to one handler invocation.
            await PublishWhenBrokerRecoversAsync(dispatcher, message, TestContext.Current.CancellationToken);
            await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            await WaitUntilAsync(() => inboxProbe.CompletedAttemptsFor(message.Id) >= 2, "duplicate inbox delivery", TimeSpan.FromSeconds(15));
            Assert.Equal(1, inboxProbe.AdmittedAttemptsFor(message.Id));
            Assert.Equal(1, Volatile.Read(ref handlerCalls));
            await using var verifyScope = serviceProvider.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ChaosInboxDbContext>();
            Assert.Equal(2, await verifyDb.Set<InboxReceipt>().CountAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await subscriber.StopAsync(TestContext.Current.CancellationToken);
            subscriber.Dispose();
            try
            {
                await RemoveConfirmBlackholeToxicAsync();
            }
            catch (Exception) // pubsoft:exempt PUBSOFT041 "best-effort chaos cleanup"
            {
            }
            await CleanupTopologyAsync(cleanupChannel, queue, exchange);
        }
    }

    private static async Task RunRecoveryChaosAsync(
        string scenario,
        Func<Task> injectFaultAsync,
        Func<Task> clearFaultAsync)
    {
        var broker = Environment.GetEnvironmentVariable("PUBSOFT_AMQP_CHAOS")!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var exchange = $"pubsoft.chaos.{scenario}.{suffix}";
        var queue = $"pubsoft.chaos.{scenario}.{suffix}";
        var eventType = $"chaos.{scenario}";
        var received = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var firstReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var subscriber = new AmqpInboxSubscriber(
            ChaosInboxOptions(broker, exchange, queue, $"chaos-{scenario}-{suffix}"),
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
        await using var dispatcher = ChaosDispatcher(broker, exchange);

        try
        {
            await subscriber.StartAsync(TestContext.Current.CancellationToken);
            await WaitForTopologyAsync(broker, queue, TestContext.Current.CancellationToken);
            await dispatcher.DispatchAsync(Msg(eventType, """{"n":1}"""), TestContext.Current.CancellationToken);
            await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            try
            {
                await injectFaultAsync();
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    dispatcher.DispatchAsync(Msg(eventType, """{"n":0}"""), TestContext.Current.CancellationToken));
            }
            finally
            {
                await clearFaultAsync();
            }

            await PublishWhenBrokerRecoversAsync(dispatcher, Msg(eventType, """{"n":2}"""), TestContext.Current.CancellationToken);
            await secondReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.True(received.ContainsKey("""{"n":1}"""));
            Assert.True(received.ContainsKey("""{"n":2}"""));
            Assert.False(received.ContainsKey("""{"n":0}"""));
        }
        finally
        {
            await subscriber.StopAsync(TestContext.Current.CancellationToken);
            subscriber.Dispose();
            await CleanupTopologyAsync(cleanupChannel, queue, exchange);
        }
    }

    private static AmqpInboxOptions ChaosInboxOptions(string broker, string exchange, string queue, string consumerName)
        => new()
        {
            BrokerUri = broker,
            Exchange = exchange,
            Queue = queue,
            ConsumerName = consumerName,
            ReconnectDelay = TimeSpan.FromMilliseconds(200),
            ReconnectJitterRatio = 0,
        };

    private static AmqpOutboxDispatcher ChaosDispatcher(string broker, string exchange)
        => new(new AmqpOutboxOptions
        {
            BrokerUri = broker,
            Exchange = exchange,
            PublishTimeout = TimeSpan.FromSeconds(2),
        });

    private static async Task CleanupTopologyAsync(IChannel cleanupChannel, string queue, string exchange)
    {
        try
        {
            await cleanupChannel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
            await cleanupChannel.ExchangeDeleteAsync(exchange);
        }
        catch (Exception) // pubsoft:exempt PUBSOFT041 "best-effort chaos cleanup — connection may be recovering"
        {
        }
    }

    private static string ToxiproxyProxyName
        => Environment.GetEnvironmentVariable("PUBSOFT_AMQP_TOXIPROXY_NAME") ?? "amqp";

    private static HttpClient CreateToxiproxyClient()
        => new() { BaseAddress = new Uri(Environment.GetEnvironmentVariable("PUBSOFT_AMQP_TOXIPROXY")!) };

    private static async Task PostToxiproxyAsync(string path, object payload)
    {
        using var client = CreateToxiproxyClient();
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(path, content, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static Task AddToxicAsync(string name, string type, string stream, object attributes)
        => PostToxiproxyAsync($"/proxies/{ToxiproxyProxyName}/toxics", new
        {
            name,
            type,
            stream,
            toxicity = 1.0,
            attributes,
        });

    private static async Task RemoveToxicAsync(string name)
    {
        using var client = CreateToxiproxyClient();
        using var response = await client.DeleteAsync($"/proxies/{ToxiproxyProxyName}/toxics/{name}", TestContext.Current.CancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }

    private static Task AddResetPeerToxicAsync()
        => AddToxicAsync("reset-upstream", "reset_peer", "upstream", new { timeout = 0 });

    private static Task RemoveResetPeerToxicAsync() => RemoveToxicAsync("reset-upstream");

    private static Task AddConfirmBlackholeToxicAsync()
        => AddToxicAsync("blackhole-downstream", "timeout", "downstream", new { timeout = 0 });

    private static Task RemoveConfirmBlackholeToxicAsync() => RemoveToxicAsync("blackhole-downstream");

    private static async Task AddLatencyToxicsAsync()
    {
        await AddToxicAsync("latency-upstream", "latency", "upstream", new { latency = 150, jitter = 50 });
        await AddToxicAsync("latency-downstream", "latency", "downstream", new { latency = 150, jitter = 50 });
    }

    private static async Task RemoveLatencyToxicsAsync()
        => await Task.WhenAll(RemoveToxicAsync("latency-upstream"), RemoveToxicAsync("latency-downstream"));

    private static Task SetProxyEnabledAsync(bool enabled)
        => PostToxiproxyAsync($"/proxies/{ToxiproxyProxyName}", new { enabled });

    private static async Task WaitForQueueMessagesAsync(
        string container,
        string queue,
        int expectedMessages,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        var pattern = $"(?m)^{Regex.Escape(queue)}\\s+{expectedMessages}(?:\\s|$)";
        string? lastQueueState = null;
        while (DateTime.UtcNow < deadline)
        {
            lastQueueState = await DockerCliAsync(
                "exec", container, "rabbitmqctl", "list_queues", "-q", "name", "messages");
            if (Regex.IsMatch(lastQueueState, pattern))
                return;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException(
            $"Queue '{queue}' did not reach {expectedMessages} message(s) within {timeout}. Last rabbitmqctl output: {lastQueueState}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out waiting for {description}.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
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
                throw new TimeoutException("The AMQP publisher did not recover within 45 seconds of the failure window.");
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

    private static Task<string> DockerAsync(string container, string action) => DockerCliAsync(action, container);

    private static async Task<string> DockerCliAsync(params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "docker",
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in args)
            process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        var error = await errorTask;
        var output = await outputTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"docker {string.Join(' ', args)} failed: {error}");
        return output;
    }

    private sealed class ChaosTenantContext : ITenantContext
    {
        public long? TenantId => 73;
    }

    private sealed class ChaosInboxDbContext(DbContextOptions<ChaosInboxDbContext> options)
        : PubSoftDbContext(options, new ChaosTenantContext())
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftOutbox();
        }
    }

    private sealed class InboxDeliveryProbe
    {
        private readonly object _gate = new();
        private readonly Dictionary<long, int> _completedAttempts = new();
        private readonly Dictionary<long, int> _admittedAttempts = new();

        public int CompletedAttemptsFor(long messageId)
        {
            lock (_gate)
                return _completedAttempts.TryGetValue(messageId, out var attempts) ? attempts : 0;
        }

        public int AdmittedAttemptsFor(long messageId)
        {
            lock (_gate)
                return _admittedAttempts.TryGetValue(messageId, out var attempts) ? attempts : 0;
        }

        public void NoteCompletedDelivery(long messageId, bool admitted)
        {
            lock (_gate)
            {
                _completedAttempts.TryGetValue(messageId, out var completedAttempts);
                _completedAttempts[messageId] = completedAttempts + 1;
                if (admitted)
                {
                    _admittedAttempts.TryGetValue(messageId, out var admittedAttempts);
                    _admittedAttempts[messageId] = admittedAttempts + 1;
                }
            }
        }
    }

    private sealed class CountingInboxMessageProcessor(
        EfCoreInboxMessageProcessor<ChaosInboxDbContext> inner,
        InboxDeliveryProbe probe) : IInboxMessageProcessor
    {
        public async Task<bool> ProcessOnceAsync(
            string consumerName,
            long messageId,
            Func<CancellationToken, Task> handler,
            CancellationToken cancellationToken = default)
        {
            var admitted = await inner.ProcessOnceAsync(consumerName, messageId, handler, cancellationToken)
                .ConfigureAwait(false);
            probe.NoteCompletedDelivery(messageId, admitted);
            return admitted;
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
