namespace PubSoft.Authentication.Jwt;

/// <summary>Configuration for one issuer-side ML-DSA private key.</summary>
public sealed class JwtIssuerMlDsaKeyOptions
{
    /// <summary>Exact JOSE algorithm identifier: ML-DSA-44, ML-DSA-65, or ML-DSA-87.</summary>
    public required string Algorithm { get; set; }

    /// <summary>Standard base64-encoded ML-DSA private seed (32 bytes).</summary>
    public required string PrivateSeedBase64 { get; set; }
}
