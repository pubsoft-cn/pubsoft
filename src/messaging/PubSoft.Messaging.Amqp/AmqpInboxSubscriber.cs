using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PubSoft.Core;
using PubSoft.Messaging.Outbox;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PubSoft.Messaging.Amqp;


/// <summary>
/// Background subscriber that consumes AMQP-published outbox messages and feeds
/// them through <see cref="IInboxMessageProcessor"/> -- dedup via InboxReceipt
/// keyed on the message's x-outbox-id header, then invokes the handler.
/// </summary>
/// <remarks>
/// Manual ack: a delivery is acked only after <see cref="IInboxMessageProcessor"/>
/// returns (processed or already-receipted). Processing failures reject with requeue
/// so the broker redelivers -- on quorum queues reject counts toward the delivery
/// limit on every RabbitMQ version, while basic.nack requeue stopped counting in 4.3
/// and would loop a poison message forever. Bound the loop with a dead-letter
/// exchange or quorum-queue delivery limit on the broker side.
/// </remarks>
public sealed class AmqpInboxSubscriber : BackgroundService
{
    private readonly AmqpInboxOptions _options;
    private readonly IInboxMessageProcessor? _inbox;
    private readonly Func<string, string, CancellationToken, Task>? _handler;
    private readonly Func<InboxMessageContext, CancellationToken, Task>? _contextHandler;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly Func<string, string, IServiceProvider, CancellationToken, Task>? _scopedHandler;
    private readonly Func<InboxMessageContext, IServiceProvider, CancellationToken, Task>? _scopedContextHandler;
    private readonly Func<CancellationToken, Task<IConnection>>? _connectionFactory;
    private readonly ILogger<AmqpInboxSubscriber>? _logger;

    /// <param name="options">Inbox subscriber configuration (broker, queue, binding).</param>
    /// <param name="inbox">Inbox dedup pipeline -- receipts are recorded through IInboxMessageProcessor.
    /// The instance is captured for the subscriber's lifetime: only pass a singleton-safe processor.
    /// For scoped (EF-backed) processors use the IServiceScopeFactory overload.</param>
    /// <param name="handler">(eventType, payloadJson, ct) -- invoked once per unique message id.</param>
    /// <param name="logger">Optional logger for reconnect and failure diagnostics.</param>
    public AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<string, string, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger = null)
        : this(options, inbox, handler, logger, null)
    {
    }

    /// <param name="options">Inbox subscriber configuration (broker, queue, binding).</param>
    /// <param name="scopeFactory">Creates a DI scope per delivered message: the inbox processor
    /// is resolved inside the scope and disposed with it - the correct path for scoped
    /// (EF-backed) processors whose DbContext must not be captured by this singleton.</param>
    /// <param name="handler">(eventType, payloadJson, scopedProvider, ct) -- invoked once per
    /// unique message id; resolve scoped dependencies from scopedProvider so handler and
    /// inbox receipt share one DbContext/tenant scope.</param>
    /// <param name="logger">Optional logger for reconnect and failure diagnostics.</param>
    public AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<string, string, IServiceProvider, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger = null)
        : this(options, scopeFactory, handler, logger, connectionFactory: null)
    {
    }

    /// <param name="options">Inbox subscriber configuration (broker, queue, binding).</param>
    /// <param name="inbox">Inbox dedup pipeline. The instance is captured for the subscriber's lifetime.</param>
    /// <param name="handler">(messageContext, ct) -- invoked once per unique message id with transport-neutral metadata.</param>
    /// <param name="logger">Optional logger for reconnect and failure diagnostics.</param>
    public AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<InboxMessageContext, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger = null)
        : this(options, inbox, handler, logger, connectionFactory: null)
    {
    }

    /// <param name="options">Inbox subscriber configuration (broker, queue, binding).</param>
    /// <param name="scopeFactory">Creates a DI scope per delivered message.</param>
    /// <param name="handler">(messageContext, scopedProvider, ct) -- invoked once per unique message id with transport-neutral metadata.</param>
    /// <param name="logger">Optional logger for reconnect and failure diagnostics.</param>
    public AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<InboxMessageContext, IServiceProvider, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger = null)
        : this(options, scopeFactory, handler, logger, connectionFactory: null)
    {
    }

    internal AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<InboxMessageContext, IServiceProvider, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger,
        Func<CancellationToken, Task<IConnection>>? connectionFactory)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _scopedContextHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
        _connectionFactory = connectionFactory;
    }

    internal AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<string, string, IServiceProvider, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger,
        Func<CancellationToken, Task<IConnection>>? connectionFactory)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _scopedHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
        _connectionFactory = connectionFactory;
    }

    internal AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<InboxMessageContext, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger,
        Func<CancellationToken, Task<IConnection>>? connectionFactory)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _contextHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
        _connectionFactory = connectionFactory;
    }

    internal AmqpInboxSubscriber(
        AmqpInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<string, string, CancellationToken, Task> handler,
        ILogger<AmqpInboxSubscriber>? logger,
        Func<CancellationToken, Task<IConnection>>? connectionFactory)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
        _connectionFactory = connectionFactory;
    }

    /// <summary>
    /// Optional process-local consumer diagnostics recorder. Assign at construction time through an
    /// object initializer; the snapshot remains low-cardinality and contains no payload or tenant data.
    /// </summary>
    public InboxConsumerStatusTracker? StatusTracker { get; init; }

    /// <summary>The dedup key: x-outbox-id header (longstr surfaces as byte[]).</summary>
    internal static long? ExtractMessageId(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers is null
            || !properties.Headers.TryGetValue(OutboxHeaders.OutboxMessageId, out var raw)
            || raw is null)
            return null;

        var text = raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => raw.ToString()
        };
        return long.TryParse(text, out var id) && id > 0 ? id : null;
    }

    internal static string? ExtractAggregateKey(IReadOnlyBasicProperties properties)
        => ExtractHeaderString(properties, OutboxHeaders.OutboxAggregateKey);

    internal static string? ExtractCorrelationId(IReadOnlyBasicProperties properties)
    {
        var header = ExtractHeaderString(properties, OutboxHeaders.OutboxCorrelationId);
        if (!string.IsNullOrWhiteSpace(header))
            return header;
        return string.IsNullOrWhiteSpace(properties.CorrelationId) ? null : properties.CorrelationId;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeLoopAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested) // pubsoft:exempt PUBSOFT045 "initial establishment failed — backoff then retry"
            {
                var reconnectDelay = BoundedJitter.Apply(_options.ReconnectDelay, _options.ReconnectJitterRatio);
                _logger?.LogWarning(exception,
                    "AMQP inbox subscription establishment failed; retrying in {Delay}.", reconnectDelay);
                await Task.Delay(reconnectDelay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private static string? ExtractHeaderString(IReadOnlyBasicProperties properties, string header)
    {
        if (properties.Headers is null
            || !properties.Headers.TryGetValue(header, out var raw)
            || raw is null)
            return null;
        var text = raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string value => value,
            _ => raw.ToString()
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private async Task ConsumeLoopAsync(CancellationToken stoppingToken)
    {
        // Recovery ownership is delegated to the client: connection loss heals the same
        // channel instance including queue/binding topology and this consumer subscription,
        // so the loop below must not race it with handwritten reconnection. The outer retry
        // in ExecuteAsync covers only initial establishment, which recovery cannot reach.
        var connection = _connectionFactory is { } connectionFactory
            ? await connectionFactory(stoppingToken).ConfigureAwait(false)
            : await new ConnectionFactory
            {
                Uri = new Uri(_options.BrokerUri),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
            }.CreateConnectionAsync(stoppingToken).ConfigureAwait(false);
        var recoveryState = new ConnectionRecoveryState();
        IChannel channel;
        try
        {
            connection.ConnectionShutdownAsync += (_, _) =>
            {
                recoveryState.InProgress = true;
                return Task.CompletedTask;
            };
            connection.RecoverySucceededAsync += (_, _) =>
            {
                recoveryState.InProgress = false;
                return Task.CompletedTask;
            };
            connection.ConnectionRecoveryErrorAsync += (_, _) =>
            {
                recoveryState.InProgress = true;
                return Task.CompletedTask;
            };
            channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await DisposeConnectionBestEffortAsync(connection).ConfigureAwait(false);
            throw;
        }

        await using (connection)
        {
            (string ConsumerTag, SubscriptionState State) subscription;
            try
            {
                subscription = await SubscribeAsync(channel, stoppingToken).ConfigureAwait(false);
            }
            catch
            {
                await DisposeChannelBestEffortAsync(channel).ConfigureAwait(false);
                throw;
            }

            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break; // graceful shutdown — fall through to the consumer cancel below
                    }

                    StatusTracker?.RecordHeartbeat();
                    if (channel.IsOpen)
                    {
                        if (!subscription.State.ConsumerCancelled)
                            continue;
                        if (!connection.IsOpen || recoveryState.InProgress)
                            continue; // recovery in flight — re-evaluate on the next tick

                        // The broker cancelled the consumer (queue deleted or management cancel)
                        // while the channel stayed healthy — recovery never restores that either.
                        // Resubscribe in place; DeclareTopology recreates the queue when enabled.
                        try
                        {
                            subscription = await SubscribeAsync(channel, stoppingToken).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (!stoppingToken.IsCancellationRequested) // pubsoft:exempt PUBSOFT045 "resubscribe failure — backoff then retry"
                        {
                            var resubscribeDelay = BoundedJitter.Apply(_options.ReconnectDelay, _options.ReconnectJitterRatio);
                            _logger?.LogWarning(exception,
                                "AMQP inbox consumer was cancelled by the broker; resubscribe failed, retrying in {Delay}.", resubscribeDelay);
                            await Task.Delay(resubscribeDelay, stoppingToken).ConfigureAwait(false);
                        }
                        continue;
                    }
                    if (!connection.IsOpen)
                        continue; // connection-level loss: automatic recovery is already healing it
                    if (recoveryState.InProgress)
                    {
                        // The socket reopens before topology, channels, and consumers finish
                        // recovering. IsOpen alone cannot distinguish that window from an
                        // independent channel death; the connection recovery events can.
                        continue;
                    }

                    // The one case automatic recovery never restores: a channel that died
                    // independently while its connection stays open. Rebuild on the same
                    // connection, commit the replacement, then dispose the dead instance.
                    try
                    {
                        var replacement = await connection.CreateChannelAsync(cancellationToken: stoppingToken)
                            .ConfigureAwait(false);
                        (string ConsumerTag, SubscriptionState State) replacementSubscription;
                        try
                        {
                            replacementSubscription = await SubscribeAsync(replacement, stoppingToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            await DisposeChannelBestEffortAsync(replacement).ConfigureAwait(false);
                            throw;
                        }

                        var dead = channel;
                        channel = replacement;
                        subscription = replacementSubscription;
                        await DisposeChannelBestEffortAsync(dead).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (!stoppingToken.IsCancellationRequested) // pubsoft:exempt PUBSOFT045 "rebuild failure — backoff then retry"
                    {
                        var reconnectDelay = BoundedJitter.Apply(_options.ReconnectDelay, _options.ReconnectJitterRatio);
                        _logger?.LogWarning(exception, "AMQP inbox channel rebuild failed; retrying in {Delay}.", reconnectDelay);
                        await Task.Delay(reconnectDelay, stoppingToken).ConfigureAwait(false);
                    }
                }

                if (channel.IsOpen)
                {
                    try
                    {
                        await channel.BasicCancelAsync(subscription.ConsumerTag, noWait: false, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception) // pubsoft:exempt PUBSOFT045 "shutdown cancel best-effort — disposal follows"
                    {
                        _logger?.LogDebug(exception, "AMQP inbox consumer cancel failed during shutdown.");
                    }
                }
            }
            finally
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task DisposeChannelBestEffortAsync(IChannel channel)
    {
        try
        {
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) // pubsoft:exempt PUBSOFT045 "cleanup failure must not mask the active subscription or original establishment error"
        {
            _logger?.LogWarning(exception, "Failed to dispose an AMQP inbox channel.");
        }
    }

    private async Task DisposeConnectionBestEffortAsync(IConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) // pubsoft:exempt PUBSOFT045 "cleanup failure must not mask the original establishment error"
        {
            _logger?.LogWarning(exception, "Failed to dispose an AMQP inbox connection.");
        }
    }

    private async Task<(string ConsumerTag, SubscriptionState State)> SubscribeAsync(IChannel channel, CancellationToken stoppingToken)
    {
        if (_options.DeclareTopology)
        {
            await channel.ExchangeDeclareAsync(
                    _options.Exchange, _options.ExchangeType, durable: true, autoDelete: false,
                    arguments: null, passive: false, noWait: false, stoppingToken)
                .ConfigureAwait(false);
            await channel.QueueDeclareAsync(
                    _options.Queue, durable: true, exclusive: false, autoDelete: false,
                    arguments: QueueArguments(), passive: false, noWait: false, stoppingToken)
                .ConfigureAwait(false);
            await channel.QueueBindAsync(
                    _options.Queue, _options.Exchange, _options.BindingKey,
                    arguments: null, noWait: false, stoppingToken)
                .ConfigureAwait(false);
        }

        await channel.BasicQosAsync(
                prefetchSize: 0, _options.PrefetchCount, global: false, stoppingToken)
            .ConfigureAwait(false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, args) => OnMessageAsync(channel, args, stoppingToken);
        var subscription = new SubscriptionState();
        consumer.RegisteredAsync += (_, _) =>
        {
            // Recovery re-registration clears any stale cancellation flag so the loop never
            // resubscribes on top of a consumer the client already healed in place.
            subscription.ConsumerCancelled = false;
            return Task.CompletedTask;
        };
        consumer.UnregisteredAsync += (_, _) =>
        {
            // The broker cancelled the consumer (queue deleted or management cancel) while the
            // channel stayed open. Automatic recovery never restores that — the polling loop
            // resubscribes in place. Channel/connection loss unregisters too, but the loop only
            // acts when everything else is healthy, so recovery is never raced.
            subscription.ConsumerCancelled = true;
            return Task.CompletedTask;
        };
        var consumerTag = await channel.BasicConsumeAsync(
                _options.Queue, autoAck: false, consumer, stoppingToken)
            .ConfigureAwait(false);
        _logger?.LogInformation("AMQP inbox consuming queue '{Queue}' as '{Tag}'.", _options.Queue, consumerTag);
        return (consumerTag, subscription);
    }

    private async Task OnMessageAsync(IChannel channel, BasicDeliverEventArgs args, CancellationToken stoppingToken)
    {
        try
        {
            StatusTracker?.RecordReceived();
            var messageId = ExtractMessageId(args.BasicProperties);
            if (messageId is null)
            {
                // not an outbox message - ack and drop
                _logger?.LogDebug("AMQP inbox delivery {DeliveryTag} has no {Header}; dropping.",
                    args.DeliveryTag, OutboxHeaders.OutboxMessageId);
                StatusTracker?.RecordDroppedInvalid();
                await channel.BasicAckAsync(args.DeliveryTag, multiple: false, stoppingToken).ConfigureAwait(false);
                return;
            }

            var eventType = args.RoutingKey.StartsWith(_options.EventTypePrefix, StringComparison.Ordinal)
                ? args.RoutingKey[_options.EventTypePrefix.Length..]
                : args.RoutingKey;
            var payload = args.Body.IsEmpty ? "" : Encoding.UTF8.GetString(args.Body.Span);
            var messageContext = new InboxMessageContext(
                eventType,
                payload,
                messageId.Value,
                ExtractAggregateKey(args.BasicProperties),
                ExtractCorrelationId(args.BasicProperties));
            if (_scopeFactory is not null)
            {
                // Per-message scope: inbox receipt and handler share one scoped DbContext/tenant
                // context, and the scope is disposed with the delivery - no root-captured context.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var inbox = scope.ServiceProvider.GetRequiredService<IInboxMessageProcessor>();
                var processed = await inbox.ProcessOnceAsync(
                    _options.ConsumerName,
                    messageId.Value,
                    token => _scopedContextHandler is not null
                        ? _scopedContextHandler(messageContext, scope.ServiceProvider, token)
                        : _scopedHandler!(eventType, payload, scope.ServiceProvider, token),
                    stoppingToken).ConfigureAwait(false);
                if (processed) StatusTracker?.RecordProcessed(); else StatusTracker?.RecordDuplicate();
            }
            else
            {
                var processed = await _inbox!.ProcessOnceAsync(
                    _options.ConsumerName,
                    messageId.Value,
                    token => _contextHandler is not null
                        ? _contextHandler(messageContext, token)
                        : _handler!(eventType, payload, token),
                    stoppingToken).ConfigureAwait(false);
                if (processed) StatusTracker?.RecordProcessed(); else StatusTracker?.RecordDuplicate();
            }
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            StatusTracker?.RecordFailure(exception.GetType().Name);
            _logger?.LogError(exception,
                "AMQP inbox delivery {DeliveryTag} processing failed; rejecting for redelivery.", args.DeliveryTag);
            try
            {
                await channel.BasicRejectAsync(args.DeliveryTag, requeue: true, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception nackException)
            {
                _logger?.LogError(nackException,
                    "AMQP inbox reject failed for delivery {DeliveryTag}; the broker redelivers on reconnect.", args.DeliveryTag);
            }
        }
    }

    private Dictionary<string, object?>? QueueArguments()
    {
        Dictionary<string, object?>? arguments = null;
        if (_options.QueueType is { } queueType)
            (arguments ??= [])["x-queue-type"] = queueType;
        if (_options.DeliveryLimit is { } limit)
            (arguments ??= [])["x-delivery-limit"] = limit;
        if (_options.DeadLetterExchange is { } dlx)
            (arguments ??= [])["x-dead-letter-exchange"] = dlx;
        if (_options.DeadLetterRoutingKey is { } dlrk)
            (arguments ??= [])["x-dead-letter-routing-key"] = dlrk;
        return arguments;
    }

    private sealed class ConnectionRecoveryState
    {
        public volatile bool InProgress;
    }

    private sealed class SubscriptionState
    {
        public volatile bool ConsumerCancelled;
    }
}
