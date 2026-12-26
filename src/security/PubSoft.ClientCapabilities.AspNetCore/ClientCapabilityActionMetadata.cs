namespace PubSoft.ClientCapabilities.AspNetCore;

/// <summary>
/// Endpoint metadata recording the capability action vocabulary entry an endpoint is gated behind -
/// control-plane discovery can inventory which machine-facing actions exist without parsing source.
/// </summary>
/// <param name="Action">The capability action vocabulary entry the endpoint is gated behind.</param>
public sealed record ClientCapabilityActionMetadata(string Action);
