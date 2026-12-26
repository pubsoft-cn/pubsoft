using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;


/// <summary>JWT signing/validation helpers with explicit RSA, ML-DSA, and symmetric profiles.</summary>
public static class JwtSigning
{
    /// <summary>Generates an RSA signing key.</summary>
    public static RsaSigningKeyMaterial CreateRsaKey(string keyId, int keySize = 2048)
    {
        ValidateKeyId(keyId);
        if (keySize < 2048 || keySize > 8192 || keySize % 256 != 0)
            throw new ArgumentOutOfRangeException(nameof(keySize), "RSA keys must be between 2048 and 8192 bits in 256-bit increments.");

        return new RsaSigningKeyMaterial(keyId, RSA.Create(keySize));
    }

    /// <summary>Imports an RSA private key from PEM.</summary>
    public static RsaSigningKeyMaterial ImportFromPem(string keyId, string privateKeyPem)
    {
        ValidateKeyId(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPem);
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(privateKeyPem);
            if (rsa.KeySize < 2048)
                throw new CryptographicException("RSA signing keys must be at least 2048 bits.");
            return new RsaSigningKeyMaterial(keyId, rsa);
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    /// <summary>Imports an RSA public key (public parameters only) for token validation.</summary>
    public static RsaSigningKeyMaterial ImportRsaPublicKey(string keyId, RSA publicKey)
    {
        ValidateKeyId(keyId);
        ArgumentNullException.ThrowIfNull(publicKey);
        var parameters = publicKey.ExportParameters(false);
        if (parameters.Modulus is null || parameters.Exponent is null)
            throw new CryptographicException("An RSA public key with modulus and exponent is required.");

        var rsa = RSA.Create();
        try
        {
            rsa.ImportParameters(parameters);
            if (rsa.KeySize < 2048)
                throw new CryptographicException("RSA signing keys must be at least 2048 bits.");
            return new RsaSigningKeyMaterial(keyId, rsa);
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    /// <summary>Generates an ML-DSA signing key with the default ML-DSA-65 parameter set.</summary>
    public static MlDsaSigningKeyMaterial CreateMlDsaKey(string keyId)
        => CreateMlDsaKey(keyId, MLDsaAlgorithm.MLDsa65);

    /// <summary>Generates an ML-DSA signing key.</summary>
    public static MlDsaSigningKeyMaterial CreateMlDsaKey(string keyId, MLDsaAlgorithm algorithm)
    {
        ValidateKeyId(keyId);
        algorithm = ValidateMlDsaAlgorithm(algorithm);
        EnsureMlDsaSupported();
        return new MlDsaSigningKeyMaterial(keyId, MLDsa.GenerateKey(algorithm));
    }

    /// <summary>Imports an ML-DSA private seed. JOSE private-key interchange uses this 32-byte seed form.</summary>
    public static MlDsaSigningKeyMaterial ImportMlDsaPrivateSeed(string keyId, MLDsaAlgorithm algorithm, ReadOnlySpan<byte> privateSeed)
    {
        ValidateKeyId(keyId);
        algorithm = ValidateMlDsaAlgorithm(algorithm);
        if (privateSeed.Length != algorithm.PrivateSeedSizeInBytes)
            throw new ArgumentOutOfRangeException(nameof(privateSeed), $"An {algorithm.Name} private seed must be exactly {algorithm.PrivateSeedSizeInBytes} bytes.");
        EnsureMlDsaSupported();
        return new MlDsaSigningKeyMaterial(keyId, MLDsa.ImportMLDsaPrivateSeed(algorithm, privateSeed));
    }

    /// <summary>Imports an ML-DSA expanded private key.</summary>
    public static MlDsaSigningKeyMaterial ImportMlDsaPrivateKey(string keyId, MLDsaAlgorithm algorithm, ReadOnlySpan<byte> privateKey)
    {
        ValidateKeyId(keyId);
        algorithm = ValidateMlDsaAlgorithm(algorithm);
        if (privateKey.Length != algorithm.PrivateKeySizeInBytes)
            throw new ArgumentOutOfRangeException(nameof(privateKey), $"An {algorithm.Name} private key must be exactly {algorithm.PrivateKeySizeInBytes} bytes.");
        EnsureMlDsaSupported();
        return new MlDsaSigningKeyMaterial(keyId, MLDsa.ImportMLDsaPrivateKey(algorithm, privateKey));
    }

    /// <summary>Imports an ML-DSA public key (public parameters only) for token validation.</summary>
    public static MlDsaSigningKeyMaterial ImportMlDsaPublicKey(string keyId, MLDsaAlgorithm algorithm, ReadOnlySpan<byte> publicKey)
    {
        ValidateKeyId(keyId);
        algorithm = ValidateMlDsaAlgorithm(algorithm);
        if (publicKey.Length != algorithm.PublicKeySizeInBytes)
            throw new ArgumentOutOfRangeException(nameof(publicKey), $"An {algorithm.Name} public key must be exactly {algorithm.PublicKeySizeInBytes} bytes.");
        EnsureMlDsaSupported();
        return new MlDsaSigningKeyMaterial(keyId, MLDsa.ImportMLDsaPublicKey(algorithm, publicKey));
    }

    /// <summary>
    /// Imports a public RSA or AKP/ML-DSA JWK for token validation. Private key fields, missing
    /// algorithm metadata, weak RSA keys, malformed key material, and unsupported algorithms are rejected.
    /// </summary>
    public static IJwtPublicSigningKeyMaterial ImportPublicJwk(JsonWebKey publicKey)
    {
        ValidatePublicJwk(publicKey);
        if (string.Equals(publicKey.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal))
        {
            var rsa = RSA.Create();
            try
            {
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Base64UrlEncoder.DecodeBytes(publicKey.N),
                    Exponent = Base64UrlEncoder.DecodeBytes(publicKey.E)
                });
                return new RsaSigningKeyMaterial(publicKey.Kid, rsa);
            }
            catch
            {
                rsa.Dispose();
                throw;
            }
        }

        var algorithm = GetMlDsaAlgorithm(publicKey.Alg);
        return ImportMlDsaPublicKey(publicKey.Kid, algorithm, Base64UrlEncoder.DecodeBytes(publicKey.Pub));
    }

    /// <summary>Generates a fresh symmetric (HS256) signing key of at least 256 bits.</summary>
    public static SymmetricSigningKeyMaterial CreateSymmetricKey(string keyId, int keySizeBits = 256)
    {
        ValidateKeyId(keyId);
        if (keySizeBits < 256 || keySizeBits > 1024 || keySizeBits % 8 != 0)
            throw new ArgumentOutOfRangeException(nameof(keySizeBits), "Symmetric signing keys must be between 256 and 1024 bits.");

        return new SymmetricSigningKeyMaterial(keyId, RandomNumberGenerator.GetBytes(keySizeBits / 8));
    }

    /// <summary>Imports raw symmetric key bytes. Keys below 256 bits are rejected.</summary>
    public static SymmetricSigningKeyMaterial ImportSymmetricKey(string keyId, ReadOnlySpan<byte> keyBytes)
    {
        ValidateKeyId(keyId);
        if (keyBytes.Length < 32 || keyBytes.Length > 128)
            throw new ArgumentOutOfRangeException(nameof(keyBytes), "Symmetric signing keys must be between 256 and 1024 bits.");

        return new SymmetricSigningKeyMaterial(keyId, keyBytes.ToArray());
    }

    /// <summary>
    /// Resolves symmetric key material from configuration text, the shared encoding contract for
    /// every stringly-typed secret surface (machine-token signing keys, bearer validation secrets):
    /// a <c>base64:</c> prefix decodes the remainder as Base64 key material - the lossless shape for
    /// full-entropy binary keys - while a bare value is the raw UTF-8 key text itself. One logical
    /// secret therefore configures identically on the signing and the validation side; passing the
    /// same value through both never produces the signature mismatch that divergent encodings caused.
    /// The byte length rules are unchanged: resolved material must be 256-1024 bits.
    /// </summary>
    public static byte[] ResolveSymmetricKeyBytes(string keyText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyText);
        const string prefix = "base64:";
        if (keyText.StartsWith(prefix, StringComparison.Ordinal))
        {
            var encoded = keyText[prefix.Length..];
            try
            {
                return Convert.FromBase64String(encoded);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException(
                    "The base64:-prefixed symmetric key is not valid Base64 - either fix the encoding or drop the prefix for raw UTF-8 key text.",
                    nameof(keyText), ex);
            }
        }

        return Encoding.UTF8.GetBytes(keyText);
    }

    /// <summary>Imports a Base64-encoded symmetric (HS256) key. The decoded key material must be 256-1024 bits (32-128 bytes) - measure full-entropy key bytes, never passphrase text. Per RFC 2104 section 3 keys below the hash output length are strongly discouraged; hosts migrating legacy text keys can re-encode them with <c>Convert.ToBase64String(Encoding.UTF8.GetBytes(text))</c>.</summary>
    public static SymmetricSigningKeyMaterial ImportSymmetricKey(string keyId, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        byte[] keyBytes;
        try
        {
            keyBytes = Convert.FromBase64String(key);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException(
                "Symmetric signing keys must be Base64-encoded key material, not raw text - re-encode legacy text keys with Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).",
                nameof(key), ex);
        }
        return ImportSymmetricKey(keyId, keyBytes);
    }

    /// <summary>
    /// Issues an access token with the exact algorithm bound to the supplied key material.
    /// The algorithm is always an explicit key property and never a fallback.
    /// </summary>
    public static string CreateAccessToken(
        IJwtSigningKeyMaterial keyMaterial,
        string issuer,
        string audience,
        IReadOnlyDictionary<string, string> claims,
        TimeSpan lifetime,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(keyMaterial);
        ValidateKeyMaterial(keyMaterial);
        ValidateIssuerOrAudience(issuer, nameof(issuer));
        ValidateIssuerOrAudience(audience, nameof(audience));
        ArgumentNullException.ThrowIfNull(claims);
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(lifetime), "JWT lifetime must be positive and no longer than one day.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        if (claims.ContainsKey(JwtRegisteredClaimNames.Iat))
            throw new ArgumentException(
                "The iat claim is owned by the minting factory - it is always the actual issuance time. " +
                "A caller-supplied iat would let arbitrary claims rewrite revocation-epoch ordering.",
                nameof(claims));
        // iat rides every token as a JSON number (RFC 7519 NumericDate): revocation epochs compare
        // issuance time against the stored epoch, and third-party consumers read the standard shape.
        var jwtClaims = claims.Select(pair =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            ArgumentNullException.ThrowIfNull(pair.Value);
            return new Claim(pair.Key, pair.Value);
        }).Append(new Claim(
            JwtRegisteredClaimNames.Iat,
            EpochTime.GetIntDate(now.UtcDateTime).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ClaimValueTypes.Integer64));
        var credentials = new SigningCredentials(keyMaterial.SecurityKey, keyMaterial.Algorithm);
        var token = new JwtSecurityToken(
            issuer,
            audience,
            jwtClaims,
            now.UtcDateTime,
            now.Add(lifetime).UtcDateTime,
            credentials);
        token.Header[JwtHeaderParameterNames.Kid] = keyMaterial.KeyId;
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// Validates a token against key material, returning scalar claims. Duplicate JSON object members
    /// and multi-valued claim types fail validation.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ValidateAccessToken(
        string token,
        string issuer,
        string audience,
        IJwtSigningKeyMaterial keyMaterial,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null)
    {
        ArgumentNullException.ThrowIfNull(keyMaterial);
        ValidateKeyMaterial(keyMaterial);
        ValidateIssuerOrAudience(issuer, nameof(issuer));
        ValidateIssuerOrAudience(audience, nameof(audience));
        var jwt = ReadTokenAndValidateKid(token, keyMaterial.KeyId);
        RequireMatchingAlgorithm(jwt, keyMaterial);
        var principal = Validate(jwt, token, issuer, audience, [keyMaterial.SecurityKey], keyMaterial.Algorithm, timeProvider, clockSkew);
        return ToClaimsDictionary(principal);
    }

    /// <summary>
    /// Validates a token against a key set selected by an exact key id, returning scalar claims. Duplicate
    /// JSON object members and multi-valued claim types fail validation.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ValidateAccessToken(
        string token,
        string issuer,
        string audience,
        IReadOnlyCollection<IJwtSigningKeyMaterial> keys,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var jwt = ReadTokenAndValidateKid(token, expectedKeyId: null);
        var keyId = jwt.Header.Kid;
        var matchingKeys = keys.Where(key => key is not null && string.Equals(key.KeyId, keyId, System.StringComparison.Ordinal)).ToArray();
        if (matchingKeys.Length != 1)
            throw new SecurityTokenSignatureKeyNotFoundException("Token key id does not identify exactly one configured signing key.");

        var keyMaterial = matchingKeys[0];
        ValidateKeyMaterial(keyMaterial);
        RequireMatchingAlgorithm(jwt, keyMaterial);
        ValidateIssuerOrAudience(issuer, nameof(issuer));
        ValidateIssuerOrAudience(audience, nameof(audience));
        var principal = Validate(jwt, token, issuer, audience, [keyMaterial.SecurityKey], keyMaterial.Algorithm, timeProvider, clockSkew);
        return ToClaimsDictionary(principal);
    }

    /// <summary>Exports a single-key public JWKS document.</summary>
    public static JwtJwksDocument ExportJwks(IJwtPublicSigningKeyMaterial keyMaterial)
    {
        ArgumentNullException.ThrowIfNull(keyMaterial);
        return ExportJwks([keyMaterial]);
    }

    /// <summary>Exports a multi-key public JWKS document.</summary>
    public static JwtJwksDocument ExportJwks(IReadOnlyCollection<IJwtPublicSigningKeyMaterial> keyMaterials)
    {
        ArgumentNullException.ThrowIfNull(keyMaterials);
        var keys = keyMaterials.ToArray();
        if (keys.Any(key => key is null))
            throw new ArgumentException("JWKS keys cannot contain null entries.", nameof(keyMaterials));
        if (keys.GroupBy(key => key.KeyId, StringComparer.Ordinal).Any(group => group.Skip(1).Any()))
            throw new ArgumentException("JWKS key ids must be unique.", nameof(keyMaterials));

        return new JwtJwksDocument
        {
            Keys = keys.Select(key =>
            {
                ValidateKeyMaterial(key);
                var jwk = key.ExportPublicJwk();
                ValidateExportedPublicJwk(key, jwk);
                return jwk;
            }).ToList()
        };
    }

    /// <summary>Validates that a JWK is a strictly shaped public RSA or ML-DSA signing key.</summary>
    public static void ValidatePublicJwk(JsonWebKey publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        ValidateKeyId(publicKey.Kid);
        if (!string.IsNullOrEmpty(publicKey.Use) && !string.Equals(publicKey.Use, "sig", StringComparison.Ordinal))
            throw new ArgumentException("Public signing JWKs must use 'sig' when use is present.", nameof(publicKey));
        if (HasSecretOrUnknownJwkMaterial(publicKey))
            throw new ArgumentException("Public JWKs cannot contain private, symmetric, or undefined key material.", nameof(publicKey));

        if (string.Equals(publicKey.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal))
        {
            if (!string.Equals(publicKey.Kty, "RSA", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(publicKey.N)
                || string.IsNullOrWhiteSpace(publicKey.E)
                || publicKey.D is not null
                || publicKey.P is not null
                || publicKey.Q is not null
                || publicKey.DP is not null
                || publicKey.DQ is not null
                || publicKey.QI is not null
                || publicKey.Oth is { Count: > 0 }
                || publicKey.Priv is not null)
                throw new ArgumentException("RSA public JWKs must contain only public n/e material and the RS256 algorithm.", nameof(publicKey));
            ValidateRsaPublicJwkMaterial(publicKey.N, publicKey.E);
            return;
        }

        if (IsMlDsaAlgorithm(publicKey.Alg))
        {
            if (!string.Equals(publicKey.Kty, "AKP", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(publicKey.Pub)
                || publicKey.Priv is not null)
                throw new ArgumentException("ML-DSA public JWKs must use kty AKP and contain only public pub material.", nameof(publicKey));
            var algorithm = GetMlDsaAlgorithm(publicKey.Alg);
            byte[] keyBytes;
            try
            {
                keyBytes = Base64UrlEncoder.DecodeBytes(publicKey.Pub);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                throw new ArgumentException("ML-DSA public JWK key material is not valid base64url.", nameof(publicKey), ex);
            }
            if (keyBytes.Length != algorithm.PublicKeySizeInBytes)
                throw new ArgumentException($"An {algorithm.Name} public key must be exactly {algorithm.PublicKeySizeInBytes} bytes.", nameof(publicKey));
            return;
        }

        throw new ArgumentException("Public JWKs must use RS256, ML-DSA-44, ML-DSA-65, or ML-DSA-87.", nameof(publicKey));
    }

    private static bool HasSecretOrUnknownJwkMaterial(JsonWebKey publicKey)
        => publicKey.K is not null
            || publicKey.D is not null
            || publicKey.P is not null
            || publicKey.Q is not null
            || publicKey.DP is not null
            || publicKey.DQ is not null
            || publicKey.QI is not null
            || publicKey.Oth is { Count: > 0 }
            || publicKey.Priv is not null
            || publicKey.AdditionalData is { Count: > 0 };

    private static JwtSecurityToken ReadTokenAndValidateKid(string token, string? expectedKeyId)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new SecurityTokenException("Malformed token.");
        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(token))
            throw new SecurityTokenException("Malformed token.");
        var jwt = handler.ReadJwtToken(token);
        if (!IsSupportedAlgorithm(jwt.Header.Alg)
            || string.IsNullOrWhiteSpace(jwt.Header.Kid)
            || (expectedKeyId is not null && !string.Equals(jwt.Header.Kid, expectedKeyId, StringComparison.Ordinal)))
            throw new SecurityTokenException("Token must use a supported explicit algorithm and a matching key id.");
        return jwt;
    }

    private static void RequireMatchingAlgorithm(JwtSecurityToken jwt, IJwtSigningKeyMaterial keyMaterial)
    {
        if (!string.Equals(jwt.Header.Alg, keyMaterial.Algorithm, StringComparison.Ordinal))
            throw new SecurityTokenException($"Token algorithm '{jwt.Header.Alg}' does not match the selected key algorithm '{keyMaterial.Algorithm}'.");
    }

    private static bool IsSupportedAlgorithm(string? algorithm)
        => string.Equals(algorithm, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal);

    private static void ValidateRsaPublicJwkMaterial(string modulus, string exponent)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = Base64UrlEncoder.DecodeBytes(modulus),
                Exponent = Base64UrlEncoder.DecodeBytes(exponent)
            });
            if (rsa.KeySize < 2048)
                throw new ArgumentException("RSA public JWKs must be at least 2048 bits.", nameof(modulus));
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or FormatException)
        {
            throw new ArgumentException("RSA public JWK parameters are malformed or weak.", nameof(modulus), ex);
        }
    }

    private static MLDsaAlgorithm GetMlDsaAlgorithm(string algorithm)
    {
        if (string.Equals(algorithm, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa44;
        if (string.Equals(algorithm, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa65;
        if (string.Equals(algorithm, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa87;
        throw new ArgumentException("Unsupported ML-DSA JOSE algorithm.", nameof(algorithm));
    }

    private static void ValidateKeyMaterial(IJwtSigningKeyMaterial keyMaterial)
    {
        ValidateKeyId(keyMaterial.KeyId);
        var matchesKeyType = keyMaterial.Algorithm switch
        {
            var algorithm when string.Equals(algorithm, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal)
                => keyMaterial.SecurityKey is RsaSecurityKey,
            var algorithm when string.Equals(algorithm, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal)
                => keyMaterial.SecurityKey is SymmetricSecurityKey,
            var algorithm when string.Equals(algorithm, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal)
                => IsMlDsaKey(keyMaterial.SecurityKey, MLDsaAlgorithm.MLDsa44),
            var algorithm when string.Equals(algorithm, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal)
                => IsMlDsaKey(keyMaterial.SecurityKey, MLDsaAlgorithm.MLDsa65),
            var algorithm when string.Equals(algorithm, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal)
                => IsMlDsaKey(keyMaterial.SecurityKey, MLDsaAlgorithm.MLDsa87),
            _ => false
        };
        if (!matchesKeyType)
            throw new ArgumentException("Key material has an unsupported algorithm or an algorithm/key-type mismatch.", nameof(keyMaterial));
    }

    private static bool IsMlDsaKey(SecurityKey securityKey, MLDsaAlgorithm algorithm)
        => securityKey is MlDsaSecurityKey mlDsaKey && mlDsaKey.MLDsa.Algorithm.Equals(algorithm);

    private static void ValidateExportedPublicJwk(IJwtPublicSigningKeyMaterial keyMaterial, JwtJwksKey jwk)
    {
        ArgumentNullException.ThrowIfNull(jwk);
        if (!string.Equals(jwk.Kid, keyMaterial.KeyId, StringComparison.Ordinal)
            || !string.Equals(jwk.Alg, keyMaterial.Algorithm, StringComparison.Ordinal)
            || !string.Equals(jwk.Use, "sig", StringComparison.Ordinal))
            throw new InvalidOperationException("Exported public JWK metadata must match the key id, algorithm, and signing use.");

        if (string.Equals(keyMaterial.Algorithm, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal))
        {
            if (!string.Equals(jwk.Kty, "RSA", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(jwk.N) || string.IsNullOrWhiteSpace(jwk.E)
                || jwk.Pub is not null)
                throw new InvalidOperationException("RSA public JWKs must contain n/e and no AKP public key field.");
            ValidateRsaJwkParameters(jwk.N, jwk.E);
            return;
        }

        if (IsMlDsaAlgorithm(keyMaterial.Algorithm))
        {
            if (!string.Equals(jwk.Kty, "AKP", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(jwk.Pub)
                || jwk.N is not null || jwk.E is not null)
                throw new InvalidOperationException("ML-DSA public JWKs must use kty AKP and contain only the pub public key field.");
            ValidateMlDsaJwkPublicKey(keyMaterial.Algorithm, jwk.Pub);
            return;
        }

        throw new InvalidOperationException("Only asymmetric public signing keys can be exported to JWKS.");
    }

    private static void ValidateRsaJwkParameters(string modulus, string exponent)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = Base64UrlEncoder.DecodeBytes(modulus),
                Exponent = Base64UrlEncoder.DecodeBytes(exponent)
            });
            if (rsa.KeySize < 2048)
                throw new InvalidOperationException("RSA public JWKs must be at least 2048 bits.");
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or FormatException)
        {
            throw new InvalidOperationException("RSA public JWK parameters are malformed.", ex);
        }
    }

    private static void ValidateMlDsaJwkPublicKey(string algorithm, string publicKey)
    {
        var mlDsaAlgorithm = algorithm switch
        {
            var value when string.Equals(value, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal) => MLDsaAlgorithm.MLDsa44,
            var value when string.Equals(value, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal) => MLDsaAlgorithm.MLDsa65,
            var value when string.Equals(value, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal) => MLDsaAlgorithm.MLDsa87,
            _ => throw new InvalidOperationException("Unsupported ML-DSA JOSE algorithm.")
        };
        byte[] keyBytes;
        try
        {
            keyBytes = Base64UrlEncoder.DecodeBytes(publicKey);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidOperationException("ML-DSA public JWK key material is not valid base64url.", ex);
        }
        if (keyBytes.Length != mlDsaAlgorithm.PublicKeySizeInBytes)
            throw new InvalidOperationException($"An {mlDsaAlgorithm.Name} public key must be exactly {mlDsaAlgorithm.PublicKeySizeInBytes} bytes.");
    }

    private static bool IsMlDsaAlgorithm(string algorithm)
        => string.Equals(algorithm, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal);

    private static MLDsaAlgorithm ValidateMlDsaAlgorithm(MLDsaAlgorithm algorithm)
    {
        ArgumentNullException.ThrowIfNull(algorithm);
        if (!algorithm.Equals(MLDsaAlgorithm.MLDsa44)
            && !algorithm.Equals(MLDsaAlgorithm.MLDsa65)
            && !algorithm.Equals(MLDsaAlgorithm.MLDsa87))
            throw new ArgumentException("Only the standardized JOSE ML-DSA-44, ML-DSA-65, and ML-DSA-87 parameter sets are supported.", nameof(algorithm));
        return algorithm;
    }

    private static void EnsureMlDsaSupported()
    {
        if (!MLDsa.IsSupported)
            throw new PlatformNotSupportedException(
                "ML-DSA is not supported by this runtime/platform. On Linux, .NET requires OpenSSL 3.5 or newer.");
    }

    private static ClaimsPrincipal Validate(
        JwtSecurityToken jwt,
        string token,
        string issuer,
        string audience,
        IEnumerable<SecurityKey> signingKeys,
        string validAlgorithm,
        TimeProvider? timeProvider,
        TimeSpan? clockSkew)
    {
        var skew = clockSkew ?? TimeSpan.FromSeconds(5);
        if (skew < TimeSpan.Zero || skew > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(clockSkew));

        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = signingKeys,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ValidAlgorithms = [validAlgorithm],
            ClockSkew = skew,
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
                return expires.HasValue && expires.Value > now - skew
                    && (!notBefore.HasValue || notBefore.Value <= now + skew);
            }
        };
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(token, validationParameters, out _);
        EnsureUniquePayloadClaimNames(token);
        return principal;
    }

    private static void EnsureUniquePayloadClaimNames(string token)
    {
        var segments = token.Split('.');
        if (segments.Length != 3)
            throw new SecurityTokenException("Malformed token.");

        byte[] payloadBytes;
        try
        {
            payloadBytes = Base64UrlEncoder.DecodeBytes(segments[1]);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new SecurityTokenException("Malformed token payload.", ex);
        }

        try
        {
            using var document = JsonDocument.Parse(payloadBytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new SecurityTokenException("JWT payload must be a JSON object.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new SecurityTokenException("JWT payload contains a duplicate claim name.");
            }
        }
        catch (JsonException ex)
        {
            throw new SecurityTokenException("Malformed token payload.", ex);
        }
    }

    private static IReadOnlyDictionary<string, string> ToClaimsDictionary(ClaimsPrincipal principal)
    {
        var claims = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var claim in principal.Claims)
        {
            if (!claims.TryAdd(claim.Type, claim.Value))
                throw new SecurityTokenException("A JWT claim type carries multiple values, but this validation profile requires scalar claims.");
        }
        return claims;
    }

    private static void ValidateKeyId(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        if (keyId.Length > 128 || keyId.Any(char.IsControl))
            throw new ArgumentException("Key ids must be at most 128 non-control characters.", nameof(keyId));
    }

    private static void ValidateIssuerOrAudience(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Any(char.IsControl))
            throw new ArgumentException("Issuer and audience cannot contain control characters.", parameterName);
    }
}
