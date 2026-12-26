using System.Text.Json.Serialization;

namespace PubSoft.Auditing.AspNetCore;

/// <summary>Wire shape of one entity-change row inside the detail response.</summary>
public sealed class AuditEntityChangeDto
{
    /// <summary>Row id.</summary>
    public long Id { get; init; }
    /// <summary>Changed entity type.</summary>
    public string EntityType { get; init; } = "";
    /// <summary>Changed entity id.</summary>
    public string EntityId { get; init; } = "";
    /// <summary>Change kind, serialized by name (<c>Created</c>/<c>Updated</c>/<c>Deleted</c>).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PubSoft.Auditing.AuditChangeKind>))]
    public PubSoft.Auditing.AuditChangeKind Kind { get; init; }
    /// <summary>Change timestamp.</summary>
    public DateTimeOffset ChangedAt { get; init; }
    /// <summary>Changed-properties payload (sensitive; suppressed by default).</summary>
    public string? PropertiesJson { get; init; }
}
