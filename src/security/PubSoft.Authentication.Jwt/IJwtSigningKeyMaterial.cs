using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>
/// Algorithm-bound JWT signing or validation key material. The algorithm is part of the key
/// contract so validation never infers it from untrusted token input alone. Implementations must
/// be immutable: key id, algorithm, and key object may not change after publication.
/// </summary>
public interface IJwtSigningKeyMaterial : IDisposable
{
    /// <summary>Key id expected in the JWT header.</summary>
    string KeyId { get; }

    /// <summary>Exact JOSE algorithm identifier used with this key.</summary>
    string Algorithm { get; }

    /// <summary>IdentityModel key wrapper used for signing or validation.</summary>
    SecurityKey SecurityKey { get; }
}
