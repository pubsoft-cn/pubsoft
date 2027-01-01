using System.Text;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PubSoft.Core;
using PubSoft.Messaging.Outbox;

namespace PubSoft.Messaging.Mqtt;


/// <summary>
/// Background subscriber that consumes MQTT-published outbox messages and feeds
/// them through <see cref="IInboxMessageProcessor"/> -- dedup via InboxReceipt
/// keyed on the message's x-outbox-id user property, then invokes the handler.
/// </summary>
public sealed class MqttInboxSubscriber : BackgroundService
{
    private readonly MqttInboxOptions _options;
    private readonly IInboxMessageProcessor? _inbox;
    private readonly Func<string, string, CancellationToken, Task>? _handler;
    private readonly Func<InboxMessageContext, CancellationToken, Task>? _contextHandler;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly Func<string, string, IServiceProvider, CancellationToken, Task>? _scopedHandler;
    private readonly Func<InboxMessageContext, IServiceProvider, CancellationToken, Task>? _scopedContextHandler;
    private readonly ILogger<MqttInboxSubscriber>? _logger;

    /// <param name="options">Inbox subscriber configuration (broker, topic filter, session).</param>
    /// <param name="inbox">Inbox dedup pipeline -- receipts are recorded through IInboxMessageProcessor.
    /// The instance is captured for the subscriber's lifetime: only pass a singleton-safe processor.
    /// For scoped (EF-backed) processors use the IServiceScopeFactory overload.</param>
    /// <param name="handler">(eventType, payloadJson, ct) -- invoked once per unique message id.</param>
    /// <param name="logger">Optional logger - subscription rejections are surfaced as errors.</param>
    public MqttInboxSubscriber(
        MqttInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<string, string, CancellationToken, Task> handler,
        ILogger<MqttInboxSubscriber>? logger = null)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
    }

    /// <param name="options">Inbox subscriber configuration (broker, topic filter, session).</param>
    /// <param name="scopeFactory">Creates a DI scope per delivered message: the inbox processor
    /// is resolved inside the scope and disposed with it - the correct path for scoped
    /// (EF-backed) processors whose DbContext must not be captured by this singleton.</param>
    /// <param name="handler">(eventType, payloadJson, scopedProvider, ct) -- invoked once per
    /// unique message id; resolve scoped dependencies from scopedProvider so handler and
    /// inbox receipt share one DbContext/tenant scope.</param>
    /// <param name="logger">Optional logger - subscription rejections are surfaced as errors.</param>
    public MqttInboxSubscriber(
        MqttInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<string, string, IServiceProvider, CancellationToken, Task> handler,
        ILogger<MqttInboxSubscriber>? logger = null)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _scopedHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
    }

    /// <param name="options">Inbox subscriber configuration (broker, topic filter, session).</param>
    /// <param name="inbox">Inbox dedup pipeline. The instance is captured for the subscriber's lifetime.</param>
    /// <param name="handler">(messageContext, ct) -- invoked once per unique message id with transport-neutral metadata.</param>
    /// <param name="logger">Optional logger - subscription rejections are surfaced as errors.</param>
    public MqttInboxSubscriber(
        MqttInboxOptions options,
        IInboxMessageProcessor inbox,
        Func<InboxMessageContext, CancellationToken, Task> handler,
        ILogger<MqttInboxSubscriber>? logger = null)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _contextHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
    }

    /// <param name="options">Inbox subscriber configuration (broker, topic filter, session).</param>
    /// <param name="scopeFactory">Creates a DI scope per delivered message.</param>
    /// <param name="handler">(messageContext, scopedProvider, ct) -- invoked once per unique message id with transport-neutral metadata.</param>
    /// <param name="logger">Optional logger - subscription rejections are surfaced as errors.</param>
    public MqttInboxSubscriber(
        MqttInboxOptions options,
        IServiceScopeFactory scopeFactory,
        Func<InboxMessageContext, IServiceProvider, CancellationToken, Task> handler,
        ILogger<MqttInboxSubscriber>? logger = null)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).CloneAndValidate();
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _scopedContextHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger;
    }

    /// <summary>
    /// Optional process-local consumer diagnostics recorder. Assign at construction time through an
    /// object initializer; the snapshot remains low-cardinality and contains no payload or tenant data.
    /// </summary>
    public InboxConsumerStatusTracker? StatusTracker { get; init; }

    // Subscription rejection does not throw - it surfaces as per-item reason codes in the
    // result. Success codes are GrantedQoS0/1/2 (0-2); anything else means the broker refused
    // the subscription (ACL, invalid filter) and no message will ever arrive.
    internal static bool HasSubscriptionFailure(MqttClientSubscribeResult result, out string reason)
        => HasSubscriptionFailure(result.Items.Select(item => item.ResultCode), out reason);

    internal static bool HasSubscriptionFailure(IEnumerable<MqttClientSubscribeResultCode> resultCodes, out string reason)
    {
        var failures = resultCodes
            .Where(code => (int)code > 2)
            .Select(code => code.ToString()) // pubsoft:exempt PUBSOFT027 "enum name render on non-hot path (rejection log line)"
            .ToArray();
        reason = string.Join(",", failures);
        return failures.Length > 0;
    }

    internal static long? ExtractMessageId(MqttApplicationMessage message)
    {
        var prop = UserProperty(message, MqttInboxHeaders.OutboxMessageId);
        return prop is not null && long.TryParse(prop.ReadValueAsString(), out var id) && id > 0 ? id : null;
    }

    internal static string? ExtractAggregateKey(MqttApplicationMessage message)
        => UserPropertyString(message, MqttInboxHeaders.OutboxAggregateKey);

    internal static string? ExtractCorrelationId(MqttApplicationMessage message)
        => UserPropertyString(message, MqttInboxHeaders.OutboxCorrelationId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e => HandleAsync(e, stoppingToken);

        var filter = _options.ShareGroup is { Length: > 0 } group
            ? $"$share/{group}/{_options.TopicFilter}"
            : _options.TopicFilter;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!client.IsConnected)
                    await ConnectAsync(client, stoppingToken).ConfigureAwait(false);
                var subscribeResult = await client.SubscribeAsync(filter, (MqttQualityOfServiceLevel)_options.QualityOfService, stoppingToken).ConfigureAwait(false);
                if (HasSubscriptionFailure(subscribeResult, out var failureReason))
                {
                    // Without this check the service would enter the idle loop below and spin
                    // forever - connected, silent, and receiving nothing. Rejection is almost
                    // always a configuration fault (ACL/filter), so make it loud and retry with
                    // backoff rather than idling or crashing on transient broker states.
                    _logger?.LogError(
                        "MQTT subscription for {Filter} was rejected by the broker ({Reason}); no messages will be received - retrying with backoff.",
                        filter, failureReason);
                    await Task.Delay(BoundedJitter.Apply(_options.ReconnectDelay, _options.ReconnectJitterRatio), stoppingToken).ConfigureAwait(false);
                    continue;
                }
                // idle until disconnected or stopped
                while (client.IsConnected && !stoppingToken.IsCancellationRequested)
                {
                    StatusTracker?.RecordHeartbeat();
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) when (!stoppingToken.IsCancellationRequested) // pubsoft:exempt PUBSOFT045 "broker lost — backoff then the loop reconnects"
            {
                await Task.Delay(BoundedJitter.Apply(_options.ReconnectDelay, _options.ReconnectJitterRatio), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private static MqttUserProperty? UserProperty(MqttApplicationMessage message, string name)
        => message.UserProperties?.FirstOrDefault(p => string.Equals(p.Name, name, System.StringComparison.Ordinal));

    private static string? UserPropertyString(MqttApplicationMessage message, string name)
    {
        var value = UserProperty(message, name)?.ReadValueAsString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private Task ConnectAsync(IMqttClient client, CancellationToken ct)
    {
        var uri = new Uri(_options.BrokerUri);
        var builder = new MqttClientOptionsBuilder()
            .WithProtocolVersion(MqttProtocolVersion.V500)
            .WithClientId(_options.ClientId)
            .WithTcpServer(uri.Host, uri.Port)
            .WithCleanSession(!_options.PersistentSession);
        if (_options.PersistentSession)
            builder.WithSessionExpiryInterval(_options.SessionExpirySeconds);
        if (_options.Username is not null)
            builder.WithCredentials(_options.Username, _options.Password ?? "");
        if (string.Equals(uri.Scheme, "mqtts", System.StringComparison.Ordinal)) builder.WithTlsOptions(o => o.UseTls());
        return client.ConnectAsync(builder.Build(), ct);
    }

    private async Task HandleAsync(MqttApplicationMessageReceivedEventArgs e, CancellationToken ct)
    {
        e.AutoAcknowledge = false;
        try
        {
            StatusTracker?.RecordReceived();
            var messageId = ExtractMessageId(e.ApplicationMessage);
            if (messageId is null)
            {
                StatusTracker?.RecordDroppedInvalid();
                await e.AcknowledgeAsync(ct).ConfigureAwait(false);
                return;
            }

            var eventType = e.ApplicationMessage.Topic.StartsWith(_options.EventTypePrefix, StringComparison.Ordinal)
                ? e.ApplicationMessage.Topic[_options.EventTypePrefix.Length..]
                : e.ApplicationMessage.Topic;
            var payload = e.ApplicationMessage.Payload.IsEmpty ? "" : Encoding.UTF8.GetString(e.ApplicationMessage.Payload);
            var messageContext = new InboxMessageContext(
                eventType,
                payload,
                messageId.Value,
                ExtractAggregateKey(e.ApplicationMessage),
                ExtractCorrelationId(e.ApplicationMessage));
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
                    ct).ConfigureAwait(false);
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
                    ct).ConfigureAwait(false);
                if (processed) StatusTracker?.RecordProcessed(); else StatusTracker?.RecordDuplicate();
            }
            e.IsHandled = true;
            await e.AcknowledgeAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
                StatusTracker?.RecordFailure(exception.GetType().Name);
            e.ProcessingFailed = true;
            throw;
        }
    }
}
