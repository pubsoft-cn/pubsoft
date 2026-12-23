namespace PubSoft.Edge;

/// <summary>Host hook deciding which edge auth schemes a request may use.</summary>
public interface IEdgeSchemePolicy
{
    /// <summary>
    /// Returns the pinned scheme for a clientId, or null to leave non-MD5 schemes unpinned.
    /// MD5 is accepted only when this returns <see cref="EdgeAuthScheme.Md5"/>.
    /// </summary>
    EdgeAuthScheme? GetAllowedScheme(string clientId);
}
