using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using PubSoft.Messaging.Outbox;
using PubSoft.Resilience;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PubSoft.Messaging.Amqp;


/// <summary>
/// Outbox dispatcher that publishes committed outbox messages to an AMQP broker (RabbitMQ).
/// Delivery semantics: publisher confirms ack broker acceptance before the outbox marks the
/// message delivered; dedup on the consumer side stays the InboxReceipt contract.
/// </summary>
/// <remarks>
/// When <see cref="AmqpOutboxOptions.Mandatory"/> is opted into, an unroutable routing key is
/// returned by the broker instead of silently dropped; with the default non-mandatory posture
/// the broker drops subscriber-less events without a return, which is the correct pub-sub
/// broadcast semantic. The broker sends the return before the confirm, so a returned message
/// id recorded before confirm completion fails the dispatch for retry. A return that races
/// past that window is logged -- the outbox row was already confirmed; topology (queue
/// bindings) is a host responsibility.
/// Connection recovery is delegated to the RabbitMQ client's automatic recovery: while the
/// connection is down, publishes fail fast and the outbox retries against the same channel
/// instance once recovery heals it. The only manual rebuild is a channel that died
/// independently on an open connection, which automatic recovery never restores.
/// </remarks>
public sealed class AmqpOutboxDispatcher : IOutboxDispatcher, IAsyncDisposable
{
    private readonly AmqpOutboxOptions _options;
    private readonly ConnectionFactory? _factory;
    private readonly Func<CancellationToken, Task<IConnection>>? _connectionFactory;
    private readonly ILogger<AmqpOutboxDispatcher>? _logger;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _unroutable = new(StringComparer.Ordinal);
    private IConnection? _connection;
    private IChannel? _channel;
    private ConnectionRecoveryState? _recoveryState;
    private int _disposed;

    /// <summary>Creates the dispatcher.</summary>
    public AmqpOutboxDispatcher(AmqpOutboxOptions options, ILogger<AmqpOutboxDispatcher>? logger = null)
        : this(options, logger, null)
    {
    }

    internal AmqpOutboxDispatcher(
        AmqpOutboxOptions options,
        ILogger<AmqpOutboxDispatcher>? logger,
        Func<CancellationToken, Task<IConnection>>? connectionFactory)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _logger = logger;
        _connectionFactory = connectionFactory;
        if (connectionFactory is null)
        {
            // Automatic recovery is load-bearing, not incidental: connection healing (including
            // redeclaring the exchange recorded by the publisher channel) is delegated to the
            // client. Pin the defaults explicitly so a client-side default change cannot
            // silently disable the recovery this dispatcher relies on.
            _factory = new ConnectionFactory
            {
                Uri = new Uri(_options.BrokerUri),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
            };
        }
    }

    /// <inheritdoc />
    public async Task DispatchAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var payload = Encoding.UTF8.GetBytes(message.PayloadJson);
        if (payload.Length > _options.MaxPayloadBytes)
            throw new InvalidOperationException(
                $"OutboxMessage {message.Id} payload ({payload.Length}B) exceeds broker limit ({_options.MaxPayloadBytes}B); use claim-check for large events.");

        var channel = await EnsureChannelAsync(cancellationToken).ConfigureAwait(false);

        var messageId = message.Id.ToString(CultureInfo.InvariantCulture);
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = messageId,
            CorrelationId = message.CorrelationId,
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [OutboxHeaders.OutboxMessageId] = messageId,
            },
        };
        if (message.AggregateKey is { } aggregateKey)
            properties.Headers[OutboxHeaders.OutboxAggregateKey] = aggregateKey;
        if (message.CorrelationId is { } correlationId)
            properties.Headers[OutboxHeaders.OutboxCorrelationId] = correlationId;

        var routingKey = _options.RoutingKeyPrefix + message.EventType;

        using var scope = DeadlineScope.Create(_options.PublishTimeout, cancellationToken);
        try
        {
            // one channel, serialized sends -- the broker returns before it confirms, so the
            // post-confirm id check maps the return to this publish unambiguously.
            await _sendGate.WaitAsync(scope.Token).ConfigureAwait(false);
            try
            {
                _unroutable.TryRemove(messageId, out _);
                try
                {
                    await channel.BasicPublishAsync(
                            _options.Exchange, routingKey, _options.Mandatory, properties, payload, scope.Token)
                        .ConfigureAwait(false);
                }
                catch (RabbitMQ.Client.Exceptions.PublishReturnException ex)
                {
                    // confirm tracking turns the broker's basic.return into this exception; surface a
                    // transport-agnostic failure so the outbox retries instead of marking delivered.
                    throw new InvalidOperationException(
                        $"AMQP broker returned outbox message {message.Id} unroutable (exchange '{_options.Exchange}', routing key '{routingKey}'): {ex.Message}",
                        ex);
                }
                if (_unroutable.TryRemove(messageId, out _))
                    throw new InvalidOperationException(
                        $"AMQP broker returned outbox message {message.Id} unroutable (exchange '{_options.Exchange}', routing key '{routingKey}'); check queue bindings.");
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch (OperationCanceledException exception) when (scope.DeadlineFired)
        {
            // Deadline evidence wins over caller cancellation: a slow broker surfacing during
            // host shutdown is still a slow broker - typed as a publish failure so the outbox
            // retries instead of reading the outage as abandonment.
            throw new TimeoutException(
                $"AMQP publish of outbox message {message.Id} timed out after {_options.PublishTimeout}.", exception);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            // Stray cancellation: no token fired, so the client pipeline canceled spontaneously -
            // unexplained, and surfaced as a retryable publish failure like a timeout.
            throw new InvalidOperationException(
                $"AMQP publish of outbox message {message.Id} was canceled without either token firing.", exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (_channel is { } channel)
            await channel.DisposeAsync().ConfigureAwait(false);
        if (_connection is { } connection)
            await connection.DisposeAsync().ConfigureAwait(false);
        _sendGate.Dispose();
        _connectGate.Dispose();
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true } open)
            return open;

        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_channel is { IsOpen: true } current)
                return current;

            if (_channel is { } closed)
            {
                // While the connection is down the client's automatic recovery is already
                // healing this very channel instance; recreating anything here would race the
                // recovery loop. Return the closed channel so the publish fails fast and the
                // outbox retries after recovery. Only a channel that died alone on an open
                // connection is never recovered -- that single case justifies a manual rebuild.
                if (_connection is not { IsOpen: true })
                    return closed;
                if (_recoveryState is { InProgress: true })
                {
                    // The socket reopens before topology and channels finish recovering, so
                    // IsOpen alone cannot distinguish that window from an independent channel
                    // death. The connection recovery events can -- fail fast and let recovery finish.
                    return closed;
                }
                return await ReplaceChannelOnOpenConnectionAsync(closed, cancellationToken).ConfigureAwait(false);
            }

            return await CreateInitialChannelAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<IChannel> CreateInitialChannelAsync(CancellationToken cancellationToken)
    {
        var previousConnection = _connection;
        IConnection? createdConnection = null;
        try
        {
            createdConnection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            var recoveryState = TrackRecoveryState(createdConnection);
            var channel = await BuildDeclaredChannelAsync(createdConnection, cancellationToken).ConfigureAwait(false);
            _channel = channel;
            _connection = createdConnection;
            _recoveryState = recoveryState;
            createdConnection = null;
            if (previousConnection is not null)
                await DisposeReplacedConnectionAsync(previousConnection).ConfigureAwait(false);
            return channel;
        }
        catch
        {
            if (createdConnection is not null)
                await DisposeReplacedConnectionAsync(createdConnection).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IChannel> ReplaceChannelOnOpenConnectionAsync(IChannel closed, CancellationToken cancellationToken)
    {
        var replacement = await BuildDeclaredChannelAsync(_connection!, cancellationToken).ConfigureAwait(false);
        _channel = replacement;
        await DisposeReplacedChannelAsync(closed).ConfigureAwait(false);
        return replacement;
    }

    private async Task<IChannel> BuildDeclaredChannelAsync(IConnection connection, CancellationToken cancellationToken)
    {
        var channel = await connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The AMQP connection returned a null channel.");
        try
        {
            channel.BasicReturnAsync += OnBasicReturnAsync;
            try
            {
                await channel.ExchangeDeclareAsync(
                        _options.Exchange, _options.ExchangeType, durable: true, autoDelete: false,
                        arguments: null, passive: false, noWait: false, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                channel.BasicReturnAsync -= OnBasicReturnAsync;
                throw;
            }
            return channel;
        }
        catch
        {
            await DisposeReplacedChannelAsync(channel).ConfigureAwait(false);
            throw;
        }
    }

    private Task<IConnection> CreateConnectionAsync(CancellationToken cancellationToken)
        => _connectionFactory is { } factory
            ? factory(cancellationToken)
            : _factory!.CreateConnectionAsync(cancellationToken);

    private static ConnectionRecoveryState TrackRecoveryState(IConnection connection)
    {
        var state = new ConnectionRecoveryState();
        connection.ConnectionShutdownAsync += (_, _) =>
        {
            state.InProgress = true;
            return Task.CompletedTask;
        };
        connection.RecoverySucceededAsync += (_, _) =>
        {
            state.InProgress = false;
            return Task.CompletedTask;
        };
        connection.ConnectionRecoveryErrorAsync += (_, _) =>
        {
            state.InProgress = true;
            return Task.CompletedTask;
        };
        return state;
    }

    private async Task DisposeReplacedChannelAsync(IChannel channel)
    {
        try
        {
            channel.BasicReturnAsync -= OnBasicReturnAsync;
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) // pubsoft:exempt PUBSOFT045 "cleanup of a replaced broker resource must not mask the publish outcome"
        {
            _logger?.LogWarning(exception, "Failed to dispose a replaced AMQP channel");
        }
    }

    private async Task DisposeReplacedConnectionAsync(IConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) // pubsoft:exempt PUBSOFT045 "cleanup of a replaced broker resource must not mask the publish outcome"
        {
            _logger?.LogWarning(exception, "Failed to dispose a replaced AMQP connection");
        }
    }

    private Task OnBasicReturnAsync(object sender, BasicReturnEventArgs args)
    {
        var messageId = args.BasicProperties.MessageId;
        if (!string.IsNullOrEmpty(messageId))
            _unroutable[messageId] = 1;
        _logger?.LogWarning(
            "AMQP broker returned message {MessageId}: {ReplyCode} {ReplyText} (exchange '{Exchange}', routing key '{RoutingKey}')",
            messageId, args.ReplyCode, args.ReplyText, args.Exchange, args.RoutingKey);
        return Task.CompletedTask;
    }

    private sealed class ConnectionRecoveryState
    {
        public volatile bool InProgress;
    }
}
