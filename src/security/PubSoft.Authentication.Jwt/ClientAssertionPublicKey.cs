using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>
/// Immutable public assertion-verification key. The key is stored as validated public JWK JSON;
/// callers materialize a fresh mutable <see cref="JsonWebKey"/> copy and dispose their own
/// verification key objects per verification, so no disposable state crosses the provider boundary.
/// </summary>
public sealed class ClientAssertionPublicKey
{
    private readonly string _publicKeyJwk;

    /// <summary>Creates an immutable copy of a validated public RSA or ML-DSA JWK.</summary>
    public ClientAssertionPublicKey(JsonWebKey publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        JwtSigning.ValidatePublicJwk(publicKey);
        KeyId = publicKey.Kid;
        Algorithm = publicKey.Alg;
        _publicKeyJwk = SerializePublicJwk(publicKey);
    }

    /// <summary>Creates an immutable key from a serialized public RSA or ML-DSA JWK.</summary>
    public ClientAssertionPublicKey(string publicKeyJwk)
        : this(new JsonWebKey(publicKeyJwk))
    {
    }

    /// <summary>The <c>kid</c> the client must present in assertion headers.</summary>
    public string KeyId { get; }

    /// <summary>Exact JOSE algorithm identifier bound to this public key.</summary>
    public string Algorithm { get; }

    /// <summary>Returns a fresh mutable copy of the validated public JWK.</summary>
    public JsonWebKey CreateJsonWebKey() => new(_publicKeyJwk);

    private static string SerializePublicJwk(JsonWebKey publicKey)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("kty", publicKey.Kty);
            writer.WriteString("kid", publicKey.Kid);
            if (!string.IsNullOrEmpty(publicKey.Use))
                writer.WriteString("use", publicKey.Use);
            writer.WriteString("alg", publicKey.Alg);
            if (string.Equals(publicKey.Kty, "RSA", StringComparison.Ordinal))
            {
                writer.WriteString("n", publicKey.N);
                writer.WriteString("e", publicKey.E);
            }
            else
            {
                writer.WriteString("pub", publicKey.Pub);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
