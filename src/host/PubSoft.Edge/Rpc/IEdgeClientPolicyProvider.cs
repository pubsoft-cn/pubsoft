namespace PubSoft.Edge;

/// <summary>Host hook supplying the registered credential policy for an edge clientId.</summary>
public interface IEdgeClientPolicyProvider
{
    /// <summary>
    /// Returns the registered policy for <paramref name="clientId"/>, or null when the client
    /// is unknown to the registry. Unknown-client handling is a gateway migration decision
    /// controlled by <see cref="EdgeGatewayOptions.UnknownClientBehavior"/>.
    /// </summary>
    EdgeClientPolicy? GetClientPolicy(string clientId);
}
