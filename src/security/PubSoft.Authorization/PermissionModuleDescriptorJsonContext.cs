using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PubSoft.Authorization;

// Reflection-free serializer metadata for the descriptor wire contract. Null members are omitted on
// the wire for cleanliness; the canonical hash form is a separate serialization that always emits them.
[SuppressMessage("ApiDesign", "RS0041:Public members should not use oblivious types",
    Justification = "System.Text.Json intentionally emits lazy JsonTypeInfo properties as nullable-oblivious in generated code.")]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PermissionModuleDescriptorDocument))]
internal sealed partial class PermissionModuleDescriptorJsonContext : JsonSerializerContext;
