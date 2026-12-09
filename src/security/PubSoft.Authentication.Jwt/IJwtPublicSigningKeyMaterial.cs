namespace PubSoft.Authentication.Jwt;

/// <summary>
/// Asymmetric JWT key material whose public representation can be published through JWKS.
/// Implementations must export public parameters only.
/// </summary>
public interface IJwtPublicSigningKeyMaterial : IJwtSigningKeyMaterial
{
    /// <summary>Exports the public JWK representation for this key.</summary>
    JwtJwksKey ExportPublicJwk();
}
