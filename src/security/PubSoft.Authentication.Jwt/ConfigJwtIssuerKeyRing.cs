using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt;

/// <summary>
/// Configuration-backed <see cref="IJwtIssuerKeyRing"/> for hosts that source key material from
/// settings/secret stores rather than a dedicated KMS. Validation is fail-closed at construction:
/// an empty ring, a missing active key id, malformed key material, duplicate ids, RSA keys below
/// 2048 bits, or unsupported ML-DSA parameter sets all throw.
/// </summary>
public sealed class ConfigJwtIssuerKeyRing : IJwtIssuerKeyRing
{
    private readonly IJwtPublicSigningKeyMaterial[] _keys;
    private bool _disposed;

    /// <summary>Creates the ring; imports and validates every configured key.</summary>
    public ConfigJwtIssuerKeyRing(JwtIssuerKeyRingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ActiveKeyId);
        ArgumentNullException.ThrowIfNull(options.Keys);
        ArgumentNullException.ThrowIfNull(options.MlDsaKeys);
        if (options.Keys.Count + options.MlDsaKeys.Count == 0)
            throw new ArgumentException("At least one issuer signing key is required.", nameof(options));
        var keyIds = options.Keys.Keys.Concat(options.MlDsaKeys.Keys).ToArray();
        if (keyIds.GroupBy(keyId => keyId, StringComparer.Ordinal).Any(group => group.Skip(1).Any()))
            throw new ArgumentException("Issuer key ids cannot appear in both Keys and MlDsaKeys.", nameof(options));
        if (!keyIds.Any(keyId => string.Equals(keyId, options.ActiveKeyId, StringComparison.Ordinal)))
            throw new ArgumentException($"ActiveKeyId '{options.ActiveKeyId}' must exactly match one entry in Keys or MlDsaKeys using ordinal comparison.", nameof(options));

        var keys = new List<IJwtPublicSigningKeyMaterial>(options.Keys.Count + options.MlDsaKeys.Count);
        try
        {
            IJwtPublicSigningKeyMaterial? active = null;
            foreach (var (keyId, pem) in options.Keys)
            {
                RsaSigningKeyMaterial material;
                try
                {
                    material = JwtSigning.ImportFromPem(keyId, pem);
                }
                catch (Exception ex) when (ex is ArgumentException or CryptographicException)
                {
                    throw new ArgumentException($"Issuer RSA key '{keyId}' is not a usable private key: {ex.Message}", nameof(options), ex);
                }
                keys.Add(material);
                if (string.Equals(keyId, options.ActiveKeyId, StringComparison.Ordinal))
                    active = material;
            }

            foreach (var (keyId, mlDsaOptions) in options.MlDsaKeys)
            {
                var material = ImportMlDsaKey(keyId, mlDsaOptions, nameof(options));
                keys.Add(material);
                if (string.Equals(keyId, options.ActiveKeyId, StringComparison.Ordinal))
                    active = material;
            }
            ActiveKey = active ?? throw new ArgumentException($"ActiveKeyId '{options.ActiveKeyId}' must exactly match one issuer key using ordinal comparison.", nameof(options));
        }
        catch
        {
            foreach (var material in keys)
                material.Dispose();
            throw;
        }
        _keys = [.. keys];
    }

    /// <inheritdoc />
    public IJwtPublicSigningKeyMaterial ActiveKey { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<IJwtPublicSigningKeyMaterial> PublishedKeys => _keys;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var material in _keys)
            material.Dispose();
    }

    private static MlDsaSigningKeyMaterial ImportMlDsaKey(
        string keyId,
        JwtIssuerMlDsaKeyOptions options,
        string parentParameterName)
    {
        ArgumentNullException.ThrowIfNull(options);
        var algorithm = ParseMlDsaAlgorithm(options.Algorithm, parentParameterName);
        byte[]? seed = null;
        try
        {
            seed = Convert.FromBase64String(options.PrivateSeedBase64);
            return JwtSigning.ImportMlDsaPrivateSeed(keyId, algorithm, seed);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or CryptographicException)
        {
            throw new ArgumentException($"Issuer ML-DSA key '{keyId}' is not a usable private seed: {ex.Message}", parentParameterName, ex);
        }
        finally
        {
            if (seed is not null)
                CryptographicOperations.ZeroMemory(seed);
        }
    }

    private static MLDsaAlgorithm ParseMlDsaAlgorithm(string value, string parameterName)
    {
        if (string.Equals(value, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa44;
        if (string.Equals(value, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa65;
        if (string.Equals(value, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal))
            return MLDsaAlgorithm.MLDsa87;
        throw new ArgumentException("ML-DSA issuer keys must use ML-DSA-44, ML-DSA-65, or ML-DSA-87.", parameterName);
    }
}
