namespace PubSoft.Messaging.Outbox;

/// <summary>Payload view for one dead-letter row. This is sensitive operational data and must be exposed only behind host authorization.</summary>
/// <param name="Id">Snowflake message id.</param>
/// <param name="EventType">Event contract key.</param>
/// <param name="PayloadJson">Raw serialized payload.</param>
public sealed record OutboxMessagePayload(
    long Id,
    string EventType,
    string PayloadJson);
