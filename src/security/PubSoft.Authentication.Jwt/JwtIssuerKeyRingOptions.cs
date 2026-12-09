namespace PubSoft.Authentication.Jwt;

/// <summary>
/// Options for <see cref="ConfigJwtIssuerKeyRing"/>. RSA keys map key ids to private keys in PEM
/// form; ML-DSA keys carry an explicit parameter set and seed. Every configured key is published
/// through JWKS; rollover is an operator concern (add the new key, flip <see cref="ActiveKeyId"/>,
/// remove the old entry once its tokens have expired).
/// </summary>
public sealed class JwtIssuerKeyRingOptions
{
    /// <summary>Default configuration section bound by the DI registration extension.</summary>
    public const string SectionName = "Jwt:IssuerKeys";

    /// <summary>Identifier of the key used to sign new tokens. Must exist in <see cref="Keys"/> or <see cref="MlDsaKeys"/>.</summary>
    public required string ActiveKeyId { get; set; }

    /// <summary>Key id -> RSA private key PEM (at least 2048 bits).</summary>
    public IReadOnlyDictionary<string, string> Keys { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Key id -> ML-DSA private seed configuration.</summary>
    public IReadOnlyDictionary<string, JwtIssuerMlDsaKeyOptions> MlDsaKeys { get; set; }
        = new Dictionary<string, JwtIssuerMlDsaKeyOptions>(StringComparer.Ordinal);
}
