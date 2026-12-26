using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;
using PubSoft.Authentication.Jwt.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>JWT bearer registration.</summary>
public static class JwtBearerAuthenticationExtensions
{
    /// <summary>Registers bearer validation (JWKS or symmetric) per the options.</summary>
    public static AuthenticationBuilder AddPubSoftJwtBearer(
        this AuthenticationBuilder builder,
        Action<PubSoftJwtBearerOptions> configure,
        string scheme = JwtBearerDefaults.AuthenticationScheme)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);

        var options = new PubSoftJwtBearerOptions();
        configure(options);
        ValidateCommonOptions(options);
        builder.Services.AddSingleton<PubSoft.Monitoring.IStartupDiagnostics>(new JwtPostureStartupDiagnostics(options));
        var useRemoteMetadata = !string.IsNullOrWhiteSpace(options.MetadataAddress);
        var useStaticJwks = !string.IsNullOrWhiteSpace(options.JwksJson);
        var useSymmetricKey = options.SymmetricKey is { Length: > 0 };
        if ((useRemoteMetadata ? 1 : 0) + (useStaticJwks ? 1 : 0) + (useSymmetricKey ? 1 : 0) != 1)
            throw new ArgumentException(
                "Configure exactly one of static JWKS, remote metadata address, or symmetric key.",
                nameof(configure));

        if (options.CheckDenylist && !builder.Services.Any(d => d.ServiceType == typeof(PubSoft.Security.ITokenDenylist)))
            throw new InvalidOperationException(
                "CheckDenylist requires a registered ITokenDenylist; register it (e.g. AddPubSoftMemoryTokenDenylist or AddPubSoftRedisTokenDenylist) before AddPubSoftJwtBearer.");
        if (options.CheckRevocationEpoch
            && !builder.Services.Any(d => d.ServiceType == typeof(PubSoft.Security.ISubjectRevocationEpochStore)))
            throw new InvalidOperationException(
                "CheckRevocationEpoch requires a registered ISubjectRevocationEpochStore; register it (e.g. AddPubSoftMemorySubjectRevocationEpochStore or AddPubSoftRedisSubjectRevocationEpochStore) before AddPubSoftJwtBearer.");

        var allowedAsymmetricAlgorithms = useSymmetricKey
            ? []
            : JwtAsymmetricAlgorithmPolicy.Validate(options.AllowedAsymmetricAlgorithms, nameof(options.AllowedAsymmetricAlgorithms));
        JsonWebKey[] keys = useStaticJwks ? ParsePublicSigningKeys(options.JwksJson, allowedAsymmetricAlgorithms) : [];
        SymmetricSecurityKey? symmetricKey = null;
        if (useSymmetricKey)
        {
            if (options.SymmetricKey!.Length < 32)
                throw new ArgumentException("Symmetric key must contain at least 256 bits.", nameof(options.SymmetricKey));
            symmetricKey = new SymmetricSecurityKey(options.SymmetricKey)
            {
                KeyId = string.IsNullOrWhiteSpace(options.SymmetricKeyId) ? null : options.SymmetricKeyId
            };
        }

        return builder.AddJwtBearer(scheme, bearerOptions =>
        {
            if (options.CheckDenylist || options.CheckRevocationEpoch)
                bearerOptions.Events = JwtDenylistEvents.Create(
                    options.DenylistCheckJti, options.DenylistSubjectClaimType, options.DenylistSubjectKeyPrefix,
                    options.CheckDenylist, options.CheckRevocationEpoch);

            bearerOptions.MapInboundClaims = false;
            bearerOptions.RefreshOnIssuerKeyNotFound = true;
            bearerOptions.BackchannelTimeout = options.BackchannelTimeout;
            if (useRemoteMetadata)
            {
                bearerOptions.MetadataAddress = options.MetadataAddress;
                bearerOptions.RequireHttpsMetadata = options.RequireHttpsMetadata;
            }
            bearerOptions.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = options.Issuer,
                ValidateAudience = true,
                ValidAudience = options.Audience,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ValidAlgorithms = useSymmetricKey
                    ? [SecurityAlgorithms.HmacSha256]
                    : allowedAsymmetricAlgorithms,
                ClockSkew = options.ClockSkew,
                TryAllIssuerSigningKeys = false,
                NameClaimType = options.NameClaimType,
                RoleClaimType = options.RoleClaimType,
                IssuerSigningKeyResolver = useSymmetricKey
                    ? (_, _, keyId, _) => string.IsNullOrWhiteSpace(keyId)
                        ? [symmetricKey!]
                        : string.Equals(symmetricKey!.KeyId, keyId, System.StringComparison.Ordinal) ? [symmetricKey] : []
                    : useRemoteMetadata
                        ? (_, securityToken, keyId, validationParameters) => ResolveSigningKeys(
                            keyId,
                            GetTokenAlgorithm(securityToken),
                            validationParameters.IssuerSigningKeys ?? [],
                            allowedAsymmetricAlgorithms)
                        : (_, securityToken, keyId, _) => ResolveSigningKeys(
                            keyId,
                            GetTokenAlgorithm(securityToken),
                            keys,
                            allowedAsymmetricAlgorithms)
            };
        });
    }

    private static IEnumerable<SecurityKey> ResolveSigningKeys(
        string? keyId,
        string? algorithm,
        IEnumerable<SecurityKey> candidates,
        IReadOnlyCollection<string> allowedAsymmetricAlgorithms)
    {
        if (string.IsNullOrWhiteSpace(keyId))
            return [];

        var matches = candidates
            .Where(key => string.Equals(key.KeyId, keyId, System.StringComparison.Ordinal)
                && (algorithm is null || string.Equals(GetKeyAlgorithm(key), algorithm, System.StringComparison.Ordinal))
                && IsPublicSigningKey(key, allowedAsymmetricAlgorithms))
            .Take(2)
            .ToArray();

        return matches.Length == 1 ? matches : [];
    }

    private static string? GetTokenAlgorithm(SecurityToken securityToken)
        => securityToken switch
        {
            JwtSecurityToken jwt => jwt.Header.Alg,
            Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jsonWebToken => jsonWebToken.Alg,
            _ => null
        };

    private static string? GetKeyAlgorithm(SecurityKey key)
    {
        if (key is JsonWebKey jwk)
            return JwtAsymmetricAlgorithmPolicy.GetEffectiveAlgorithm(jwk);
        if (key is MlDsaSecurityKey mlDsaKey)
            return JwtAsymmetricAlgorithmPolicy.GetMlDsaAlgorithmName(mlDsaKey.MLDsa.Algorithm);
        return key is RsaSecurityKey ? SecurityAlgorithms.RsaSha256 : null;
    }

    private static bool IsPublicSigningKey(SecurityKey key, IReadOnlyCollection<string> allowedAsymmetricAlgorithms)
    {
        if (key is JsonWebKey jwk)
        {
            var algorithm = JwtAsymmetricAlgorithmPolicy.GetEffectiveAlgorithm(jwk);
            if (algorithm is null || !allowedAsymmetricAlgorithms.Contains(algorithm, StringComparer.Ordinal)
                || !JwtAsymmetricAlgorithmPolicy.TryNormalizePublicJwk(jwk, out var normalized))
                return false;
            try
            {
                JwtSigning.ValidatePublicJwk(normalized);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        if (key is MlDsaSecurityKey mlDsaKey)
        {
            var algorithm = JwtAsymmetricAlgorithmPolicy.GetMlDsaAlgorithmName(mlDsaKey.MLDsa.Algorithm);
            return algorithm is not null
                && allowedAsymmetricAlgorithms.Contains(algorithm, StringComparer.Ordinal)
                && mlDsaKey.PrivateKeyStatus == PrivateKeyStatus.DoesNotExist;
        }

        if (!allowedAsymmetricAlgorithms.Contains(SecurityAlgorithms.RsaSha256, StringComparer.Ordinal)
            || key is not RsaSecurityKey rsaKey || rsaKey.KeySize < 2048)
            return false;

        try
        {
            var parameters = rsaKey.Rsa?.ExportParameters(true) ?? rsaKey.Parameters;
            return HasValidPublicRsaMaterial(parameters)
                && parameters.D is null
                && parameters.P is null
                && parameters.Q is null
                && parameters.DP is null
                && parameters.DQ is null
                && parameters.InverseQ is null;
        }
        catch (CryptographicException) when (rsaKey.Rsa is not null)
        {
            // ExportParameters(true) throws both for a genuine public-only key and for
            // provider errors/non-exportable private keys; .NET exposes no reliable
            // has-private-key bit to separate those cases. Do not treat the exception
            // itself as proof of public material: require an explicit public-half export.
            try
            {
                return HasValidPublicRsaMaterial(rsaKey.Rsa.ExportParameters(false));
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }

    private static bool HasValidPublicRsaMaterial(RSAParameters parameters)
        => parameters.Modulus is { Length: > 0 }
            && parameters.Exponent is { Length: > 0 };

    private static void ValidateCommonOptions(PubSoftJwtBearerOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Audience);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.NameClaimType);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.RoleClaimType);
        if (options.Issuer.Any(char.IsControl) || options.Audience.Any(char.IsControl))
            throw new ArgumentException("JWT issuer and audience cannot contain control characters.");
        if (!options.CheckDenylist && options.DenylistCheckJti)
            throw new ArgumentException(
                "DenylistCheckJti has no effect without CheckDenylist = true - " +
                "the jti derivation only runs as part of the denylist check. Enable CheckDenylist or remove the dead configuration.");
        if (!options.CheckDenylist && !options.CheckRevocationEpoch && !string.IsNullOrWhiteSpace(options.DenylistSubjectClaimType))
            throw new ArgumentException(
                "DenylistSubjectClaimType has no effect without CheckDenylist or CheckRevocationEpoch - " +
                "the subject key derivation only runs as part of those checks. Enable one of them or remove the dead configuration.");
        if (options.CheckRevocationEpoch && string.IsNullOrWhiteSpace(options.DenylistSubjectClaimType))
            throw new ArgumentException(
                "CheckRevocationEpoch requires DenylistSubjectClaimType - the epoch is keyed by the same derived " +
                "subject key family (DenylistSubjectKeyPrefix + exact claim value); without a subject claim type there is no key to check.");
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(options.ClockSkew));
        if (options.BackchannelTimeout <= TimeSpan.Zero || options.BackchannelTimeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(options.BackchannelTimeout));

        if (!string.IsNullOrWhiteSpace(options.MetadataAddress))
        {
            if (!Uri.TryCreate(options.MetadataAddress, UriKind.Absolute, out var metadataUri)
                || !string.IsNullOrEmpty(metadataUri.UserInfo)
                || !string.IsNullOrEmpty(metadataUri.Fragment))
                throw new ArgumentException("Metadata address must be an absolute URL without user info or fragment.", nameof(options.MetadataAddress));
            if (options.RequireHttpsMetadata && !string.Equals(metadataUri.Scheme, Uri.UriSchemeHttps, System.StringComparison.Ordinal))
                throw new ArgumentException("Metadata address must use HTTPS.", nameof(options.MetadataAddress));
            if (!options.RequireHttpsMetadata
                && !string.Equals(metadataUri.Scheme, Uri.UriSchemeHttps, System.StringComparison.Ordinal)
                && !string.Equals(metadataUri.Scheme, Uri.UriSchemeHttp, System.StringComparison.Ordinal))
                throw new ArgumentException("Metadata address must use HTTP or HTTPS.", nameof(options.MetadataAddress));
        }
    }

    private static JsonWebKey[] ParsePublicSigningKeys(string jwksJson, IReadOnlyCollection<string> allowedAsymmetricAlgorithms)
    {
        if (string.IsNullOrWhiteSpace(jwksJson) || jwksJson.Length > 256 * 1024)
            throw new ArgumentException("A non-empty JWKS document of at most 256 KiB is required.", nameof(jwksJson));

        var keys = new JsonWebKeySet(jwksJson).Keys.ToArray();
        if (keys.Length is 0 or > 64)
            throw new ArgumentException("JWKS must contain between one and 64 signing keys.", nameof(jwksJson));
        if (keys.GroupBy(key => key.Kid, StringComparer.Ordinal).Any(group => group.Skip(1).Any()))
            throw new ArgumentException("JWKS key ids must be unique.", nameof(jwksJson));
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key.Alg) || !allowedAsymmetricAlgorithms.Contains(key.Alg, StringComparer.Ordinal))
                throw new ArgumentException("JWKS contains a key whose algorithm is not explicitly allowed.", nameof(jwksJson));
            try
            {
                JwtSigning.ValidatePublicJwk(key);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"JWKS contains an invalid public signing key '{key.Kid}': {ex.Message}", nameof(jwksJson), ex);
            }
        }

        return keys;
    }
}
