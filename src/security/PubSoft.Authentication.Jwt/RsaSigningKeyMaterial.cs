using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>RSA signing key material held for token issuance; dispose to release the key.</summary>
public sealed class RsaSigningKeyMaterial : IJwtPublicSigningKeyMaterial
{
    private bool _disposed;

    internal RsaSigningKeyMaterial(string keyId, RSA rsa)
    {
        KeyId = keyId;
        Rsa = rsa;
        SecurityKey = new RsaSecurityKey(rsa) { KeyId = keyId };
    }

    /// <summary>Key id.</summary>
    public string KeyId { get; }
    /// <inheritdoc />
    public string Algorithm => SecurityAlgorithms.RsaSha256;
    /// <summary>The RSA key.</summary>
    public RSA Rsa { get; }
    /// <summary>SecurityKey wrapper.</summary>
    public RsaSecurityKey SecurityKey { get; }
    /// <inheritdoc />
    SecurityKey IJwtSigningKeyMaterial.SecurityKey => SecurityKey;

    /// <inheritdoc />
    public JwtJwksKey ExportPublicJwk()
    {
        var parameters = Rsa.ExportParameters(false);
        if (parameters.Modulus is null || parameters.Exponent is null)
            throw new CryptographicException("An RSA public key with modulus and exponent is required.");
        return new JwtJwksKey
        {
            Kty = "RSA",
            Kid = KeyId,
            Alg = Algorithm,
            N = Base64UrlEncoder.Encode(parameters.Modulus),
            E = Base64UrlEncoder.Encode(parameters.Exponent)
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        Rsa.Dispose();
        _disposed = true;
    }
}
