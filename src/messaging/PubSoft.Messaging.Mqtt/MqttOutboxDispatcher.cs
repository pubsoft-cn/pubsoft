using System.Text;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using PubSoft.Messaging.Outbox;
using PubSoft.Resilience;

namespace PubSoft.Messaging.Mqtt;


/// <summary>
/// Outbox dispatcher that publishes committed outbox messages to an MQTT broker.
/// Delivery semantics: QoS1 PUBACK confirms broker acceptance before the outbox
/// marks the message delivered; dedup on the consumer side stays the InboxReceipt contract.
/// </summary>
public sealed class MqttOutboxDispatcher : IOutboxDispatcher, IAsyncDisposable
{
    private readonly MqttOutboxOptions _options;
    private readonly IMqttClient _client;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private volatile bool _connected;

    /// <summary>Creates the dispatcher.</summary>
    public MqttOutboxDispatcher(MqttOutboxOptions options)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _client = new MqttClientFactory().CreateMqttClient();
    }

    internal IMqttClient Client => _client; // test seam

    /// <inheritdoc />
    public async Task DispatchAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var payload = Encoding.UTF8.GetBytes(message.PayloadJson);
        if (payload.Length > _options.MaxPayloadBytes)
            throw new InvalidOperationException(
                $"OutboxMessage {message.Id} payload ({payload.Length}B) exceeds broker limit ({_options.MaxPayloadBytes}B); use claim-check for large events.");

        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        var mqtt = new MqttApplicationMessageBuilder()
            .WithTopic(_options.TopicPrefix + message.EventType)
            .WithPayload(payload)
            .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)_options.QualityOfService)
            .Build();
        // dedup identity rides as MQTT5 user property - consumers key InboxReceipt on it
        mqtt.UserProperties = [new MqttUserProperty(MqttInboxHeaders.OutboxMessageId, System.Text.Encoding.UTF8.GetBytes(message.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        if (message.AggregateKey is { } agg)
            mqtt.UserProperties.Add(new MqttUserProperty(MqttInboxHeaders.OutboxAggregateKey, System.Text.Encoding.UTF8.GetBytes(agg)));
        if (message.CorrelationId is { } correlationId)
            mqtt.UserProperties.Add(new MqttUserProperty(MqttInboxHeaders.OutboxCorrelationId, System.Text.Encoding.UTF8.GetBytes(correlationId)));

        using var scope = DeadlineScope.Create(_options.PublishTimeout, cancellationToken);
        MqttClientPublishResult result;
        try
        {
            result = await _client.PublishAsync(mqtt, scope.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (scope.DeadlineFired)
        {
            // Deadline evidence wins over caller cancellation: a slow broker surfacing during
            // host shutdown is still a slow broker - typed as a publish failure so the outbox
            // retries instead of reading the outage as abandonment.
            throw new TimeoutException(
                $"MQTT publish of outbox message {message.Id} timed out after {_options.PublishTimeout}.", exception);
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
                $"MQTT publish of outbox message {message.Id} was canceled without either token firing.", exception);
        }
        if (!result.IsSuccess)
            throw new InvalidOperationException($"MQTT publish failed for outbox message {message.Id}: {result.ReasonString ?? result.ReasonCode.ToString()}"); // pubsoft:exempt PUBSOFT027 "enum name render on non-hot path (doc-gen/startup/log line)"
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_client.IsConnected)
            await _client.DisconnectAsync().ConfigureAwait(false);
        _client.Dispose();
        _connectGate.Dispose();
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_connected && _client.IsConnected) return;
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connected && _client.IsConnected) return;
            var uri = new Uri(_options.BrokerUri);
            var builder = new MqttClientOptionsBuilder()
                .WithProtocolVersion(MqttProtocolVersion.V500)
                .WithClientId(_options.ClientId)
                .WithTcpServer(uri.Host, uri.Port)
                .WithCleanSession(!_options.PersistentSession);
            if (_options.Username is not null)
                builder.WithCredentials(_options.Username, _options.Password ?? "");
            if (string.Equals(uri.Scheme, "mqtts", System.StringComparison.Ordinal)) builder.WithTlsOptions(o => o.UseTls());
            await _client.ConnectAsync(builder.Build(), ct).ConfigureAwait(false);
            _connected = true;
        }
        finally { _connectGate.Release(); }
    }
}
