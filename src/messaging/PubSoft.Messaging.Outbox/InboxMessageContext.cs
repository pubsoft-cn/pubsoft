namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Transport-neutral facts for one consumed outbox message. Metadata is propagation evidence only:
/// tenant identity is deliberately absent because trusting or mapping producer-claimed tenant data
/// is a host security decision.
/// </summary>
/// <param name="EventType">Event type after the transport-specific prefix is stripped.</param>
/// <param name="PayloadJson">Raw event payload JSON.</param>
/// <param name="MessageId">Durable outbox message id used as the inbox dedup key.</param>
/// <param name="AggregateKey">Optional producer ordering/ownership hint.</param>
/// <param name="CorrelationId">Optional opaque upstream correlation id propagated across the bus hop.</param>
public sealed record InboxMessageContext(
    string EventType,
    string PayloadJson,
    long MessageId,
    string? AggregateKey = null,
    string? CorrelationId = null);
