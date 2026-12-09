using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>ML-DSA signing key material held for token issuance or validation; dispose to release the key.</summary>
public sealed class MlDsaSigningKeyMaterial : IJwtPublicSigningKeyMaterial
{
    private bool _disposed;

    internal MlDsaSigningKeyMaterial(string keyId, MLDsa mlDsa)
    {
        KeyId = keyId;
        MLDsa = mlDsa;
        Algorithm = GetAlgorithmName(mlDsa.Algorithm);
        SecurityKey = new MlDsaSecurityKey(mlDsa) { KeyId = keyId };
    }

    /// <summary>Key id.</summary>
    public string KeyId { get; }
    /// <inheritdoc />
    public string Algorithm { get; }
    /// <summary>The ML-DSA key.</summary>
    public MLDsa MLDsa { get; }
    /// <summary>SecurityKey wrapper.</summary>
    public MlDsaSecurityKey SecurityKey { get; }
    /// <inheritdoc />
    SecurityKey IJwtSigningKeyMaterial.SecurityKey => SecurityKey;

    /// <inheritdoc />
    public JwtJwksKey ExportPublicJwk() => new()
    {
        Kty = "AKP",
        Kid = KeyId,
        Alg = Algorithm,
        Pub = Base64UrlEncoder.Encode(MLDsa.ExportMLDsaPublicKey())
    };

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        MLDsa.Dispose();
        _disposed = true;
    }

    private static string GetAlgorithmName(MLDsaAlgorithm algorithm)
    {
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa44))
            return SecurityAlgorithms.MlDsa44;
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa65))
            return SecurityAlgorithms.MlDsa65;
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa87))
            return SecurityAlgorithms.MlDsa87;
        throw new ArgumentException("Only the standardized JOSE ML-DSA-44, ML-DSA-65, and ML-DSA-87 parameter sets are supported.", nameof(algorithm));
    }
}
