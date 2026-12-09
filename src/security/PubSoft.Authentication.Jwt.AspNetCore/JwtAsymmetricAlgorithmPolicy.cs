using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PubSoft.Authentication.Jwt.AspNetCore;

internal static class JwtAsymmetricAlgorithmPolicy
{
    public static string[] Validate(string[] algorithms, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(algorithms);
        if (algorithms.Length is 0 or > 4)
            throw new ArgumentException("At least one and at most four asymmetric JWT algorithms must be configured.", parameterName);
        if (algorithms.Any(algorithm => !IsSupported(algorithm)))
            throw new ArgumentException("Asymmetric JWT algorithms must be RS256, ML-DSA-44, ML-DSA-65, or ML-DSA-87.", parameterName);
        var distinct = algorithms.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length != algorithms.Length)
            throw new ArgumentException("Asymmetric JWT algorithms must not contain duplicates.", parameterName);
        if (distinct.Any(IsMlDsa) && !MLDsa.IsSupported)
            throw new PlatformNotSupportedException(
                "ML-DSA validation is not supported by this runtime/platform. On Linux, .NET requires OpenSSL 3.5 or newer.");
        return distinct;
    }

    public static bool ContainsExact(IEnumerable<string> algorithms, string? algorithm)
        => algorithms.Contains(algorithm, StringComparer.Ordinal);

    public static bool IsSupported(string? algorithm)
        => string.Equals(algorithm, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal)
            || IsMlDsa(algorithm);

    public static bool IsMlDsa(string? algorithm)
        => string.Equals(algorithm, SecurityAlgorithms.MlDsa44, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa65, StringComparison.Ordinal)
            || string.Equals(algorithm, SecurityAlgorithms.MlDsa87, StringComparison.Ordinal);

    public static string? GetEffectiveAlgorithm(JsonWebKey key)
    {
        if (!string.IsNullOrWhiteSpace(key.Alg))
            return key.Alg;
        if (string.Equals(key.Kty, "RSA", StringComparison.Ordinal))
            return SecurityAlgorithms.RsaSha256;
        if (!string.Equals(key.Kty, "AKP", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(key.Pub))
            return null;

        byte[] publicKey;
        try
        {
            publicKey = Base64UrlEncoder.DecodeBytes(key.Pub);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return null;
        }
        if (publicKey.Length == MLDsaAlgorithm.MLDsa44.PublicKeySizeInBytes)
            return SecurityAlgorithms.MlDsa44;
        if (publicKey.Length == MLDsaAlgorithm.MLDsa65.PublicKeySizeInBytes)
            return SecurityAlgorithms.MlDsa65;
        return publicKey.Length == MLDsaAlgorithm.MLDsa87.PublicKeySizeInBytes
            ? SecurityAlgorithms.MlDsa87
            : null;
    }

    public static bool TryNormalizePublicJwk(JsonWebKey key, out JsonWebKey normalized)
    {
        normalized = key;
        var algorithm = GetEffectiveAlgorithm(key);
        if (algorithm is null || HasPrivateMaterial(key))
            return false;
        if (!string.IsNullOrWhiteSpace(key.Alg))
            return true;

        normalized = new JsonWebKey
        {
            Kty = key.Kty,
            Use = key.Use,
            Kid = key.Kid,
            Alg = algorithm,
            N = key.N,
            E = key.E,
            Pub = key.Pub
        };
        return true;
    }

    public static string? GetMlDsaAlgorithmName(MLDsaAlgorithm algorithm)
    {
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa44))
            return SecurityAlgorithms.MlDsa44;
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa65))
            return SecurityAlgorithms.MlDsa65;
        if (algorithm.Equals(MLDsaAlgorithm.MLDsa87))
            return SecurityAlgorithms.MlDsa87;
        return null;
    }
    private static bool HasPrivateMaterial(JsonWebKey key)
        => key.K is not null
            || key.D is not null
            || key.P is not null
            || key.Q is not null
            || key.DP is not null
            || key.DQ is not null
            || key.QI is not null
            || key.Oth is { Count: > 0 }
            || key.Priv is not null
            || key.AdditionalData is { Count: > 0 };


}
