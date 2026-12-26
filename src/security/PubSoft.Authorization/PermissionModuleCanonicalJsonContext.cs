using System.Text.Json.Serialization;

namespace PubSoft.Authorization;

// Canonical wire shape for descriptor content hashing. Property names and order are pinned so the
// serialization is byte-stable across builds; null members are always emitted (never omitted) because
// the canonical form predates typed serialization and its hashes are a cross-implementation contract.
internal sealed class CanonicalModuleEntry
{
    [JsonPropertyName("moduleKey")]
    [JsonPropertyOrder(0)]
    public string ModuleKey { get; set; } = "";

    [JsonPropertyName("clientCode")]
    [JsonPropertyOrder(1)]
    public string ClientCode { get; set; } = "";

    [JsonPropertyName("displayName")]
    [JsonPropertyOrder(2)]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("description")]
    [JsonPropertyOrder(3)]
    public string? Description { get; set; }

    [JsonPropertyName("availableFlags")]
    [JsonPropertyOrder(4)]
    public byte AvailableFlags { get; set; }

    [JsonPropertyName("customPermissions")]
    [JsonPropertyOrder(5)]
    public List<string> CustomPermissions { get; set; } = new();

    [JsonPropertyName("sortOrder")]
    [JsonPropertyOrder(6)]
    public int SortOrder { get; set; }

    [JsonPropertyName("apiPaths")]
    [JsonPropertyOrder(7)]
    public List<string> ApiPaths { get; set; } = new();
}

// Reflection-free metadata so the canonicalizer stays Native AOT compatible.
[JsonSerializable(typeof(List<CanonicalModuleEntry>))]
internal sealed partial class PermissionModuleCanonicalJsonContext : JsonSerializerContext;
