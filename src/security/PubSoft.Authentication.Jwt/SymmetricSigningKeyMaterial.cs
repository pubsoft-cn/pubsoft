using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;


/// <summary>
/// Explicitly selected symmetric (HMAC) JWT signing key. This exists for hosts that
/// deliberately run symmetric service-to-service tokens -- the algorithm is always an
/// explicit choice and is never a fallback from an asymmetric path.
/// </summary>
public sealed class SymmetricSigningKeyMaterial : IJwtSigningKeyMaterial
{
    private readonly byte[] _keyBytes;
    private bool _disposed;

    internal SymmetricSigningKeyMaterial(string keyId, byte[] keyBytes)
    {
        KeyId = keyId;
        _keyBytes = keyBytes;
        SecurityKey = new SymmetricSecurityKey(keyBytes) { KeyId = keyId };
    }

    /// <summary>Key id.</summary>
    public string KeyId { get; }
    /// <inheritdoc />
    public string Algorithm => SecurityAlgorithms.HmacSha256;
    /// <summary>SecurityKey wrapper.</summary>
    public SymmetricSecurityKey SecurityKey { get; }
    /// <inheritdoc />
    SecurityKey IJwtSigningKeyMaterial.SecurityKey => SecurityKey;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        CryptographicOperations.ZeroMemory(_keyBytes);
        _disposed = true;
    }
}
