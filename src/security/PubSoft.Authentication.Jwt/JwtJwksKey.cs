using System.Text.Json.Serialization;

namespace PubSoft.Authentication.Jwt;


/// <summary>One JWKS key entry. Only the fields belonging to the key type are populated.</summary>
public sealed class JwtJwksKey
{
    /// <summary>Key type.</summary>
    public string Kty { get; init; } = string.Empty;
    /// <summary>Intended use.</summary>
    public string Use { get; init; } = "sig";
    /// <summary>Key id.</summary>
    public string Kid { get; init; } = string.Empty;
    /// <summary>Algorithm.</summary>
    public string Alg { get; init; } = string.Empty;
    /// <summary>RSA modulus (base64url), present only for RSA keys.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? N { get; init; }
    /// <summary>RSA exponent (base64url), present only for RSA keys.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? E { get; init; }
    /// <summary>ML-DSA public key (base64url), present only for AKP keys.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Pub { get; init; }
}
