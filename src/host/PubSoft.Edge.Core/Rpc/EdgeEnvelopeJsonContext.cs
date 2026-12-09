using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PubSoft.Edge;

/// <summary>
/// Source-generated serializer metadata for the fixed Edge RPC envelopes. Using this
/// context keeps envelope serialization free of runtime reflection; caller params and
/// response payloads still need their own host-provided type metadata.
/// </summary>
[SuppressMessage("ApiDesign", "RS0041:Public members should not use oblivious types",
    Justification = "System.Text.Json intentionally emits lazy JsonTypeInfo properties as nullable-oblivious in generated code.")]
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(EdgeRpcRequest))]
[JsonSerializable(typeof(EdgeRpcResponse))]
public sealed partial class EdgeEnvelopeJsonContext : JsonSerializerContext;
