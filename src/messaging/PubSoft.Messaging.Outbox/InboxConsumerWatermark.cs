namespace PubSoft.Messaging.Outbox;

/// <summary>
/// Durable successful-processing watermark for one logical consumer within one tenant partition.
/// This is a progress primitive, not a business SLO: hosts decide how much lag or silence is an incident.
/// </summary>
/// <param name="ConsumerName">Logical inbox consumer name.</param>
/// <param name="TenantId">Tenant partition; null is the host partition.</param>
/// <param name="ProcessedCount">Committed inbox receipt count for the partition.</param>
/// <param name="LastProcessedAtUtc">Newest committed receipt processing timestamp.</param>
public sealed record InboxConsumerWatermark(
    string ConsumerName,
    long? TenantId,
    long ProcessedCount,
    DateTimeOffset LastProcessedAtUtc);
