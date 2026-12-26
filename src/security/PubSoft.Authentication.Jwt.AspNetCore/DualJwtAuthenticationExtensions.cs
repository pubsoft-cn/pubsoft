using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;
using PubSoft.Authentication.Jwt.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;


/// <summary>Dual-scheme JWT auth registration (local issuer + AuthServer JWKS).</summary>
public static class DualJwtAuthenticationExtensions
{
    /// <summary>Scheme name for the AuthServer JWKS validator.</summary>
    public const string AuthServerScheme = "AuthServerJwks";

    /// <summary>Registers both schemes from config; AuthServer is skipped when unconfigured.</summary>
    public static IServiceCollection AddPubSoftDualJwtAuthentication(
        this IServiceCollection services, IConfiguration configuration)
    {
        var jwtOptions = configuration.GetSection(DualJwtOptions.SectionName).Get<DualJwtOptions>()
                         ?? new DualJwtOptions();
        var authServerSection = configuration.GetSection(JwksOptions.SectionName);
        var hasAuthServer = authServerSection.Exists()
            && !string.IsNullOrWhiteSpace(authServerSection["JwksUri"] ?? authServerSection["Issuer"]);

        JwksOptions? jwksOptions = null;
        if (hasAuthServer)
        {
            jwksOptions = CompleteJwksOptions(BindJwksOptions(authServerSection));
            ValidateJwksOptions(jwksOptions);
            services.Configure<JwksOptions>(options =>
            {
                var bound = CompleteJwksOptions(BindJwksOptions(authServerSection));
                options.Issuer = bound.Issuer;
                options.JwksUri = bound.JwksUri;
                options.Audience = bound.Audience;
                options.AllowedAlgorithms = bound.AllowedAlgorithms;
                options.CacheMinutes = bound.CacheMinutes;
                options.FetchTimeoutSeconds = bound.FetchTimeoutSeconds;
                options.FailureCacheSeconds = bound.FailureCacheSeconds;
                options.AllowInsecureJwksUri = bound.AllowInsecureJwksUri;
                options.AllowUnvalidatedAudience = bound.AllowUnvalidatedAudience;
                options.NameClaimType = bound.NameClaimType;
                options.RoleClaimType = bound.RoleClaimType;
                options.CheckDenylist = bound.CheckDenylist;
                options.DenylistCheckJti = bound.DenylistCheckJti;
                options.DenylistSubjectClaimType = bound.DenylistSubjectClaimType;
                options.DenylistSubjectKeyPrefix = bound.DenylistSubjectKeyPrefix;
                options.CheckRevocationEpoch = bound.CheckRevocationEpoch;
            });
            services.AddOptions<JwksOptions>()
                .PostConfigure<Microsoft.Extensions.Logging.ILogger<JwksOptions>>((options, logger) =>
                {
                    if (string.IsNullOrWhiteSpace(options.Audience) && options.AllowUnvalidatedAudience)
                        logger.LogWarning(
                            "AuthServer:AllowUnvalidatedAudience is enabled - 'aud' is not validated on the " +
                            "AuthServerJwks scheme. Any token the issuer mints for other services is " +
                            "accepted here. Configure AuthServer:Audience instead unless this is intentional.");
                });
            services.AddSingleton<PubSoft.Monitoring.IStartupDiagnostics>(
                new DualJwtAuthServerStartupDiagnostics(jwksOptions));
            services.AddHttpClient(nameof(JwksKeyProvider));
            services.AddSingleton(sp => new JwksKeyProvider(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<JwksOptions>>(),
                sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<JwksKeyProvider>>(),
                sp.GetRequiredService<System.Net.Http.IHttpClientFactory>()));
        }

        // Resolve through the shared configuration-text encoding contract: base64: prefix decodes,
        // bare values are raw UTF-8 key text - identical semantics to machine-token signing keys,
        // so one logical shared secret configures identically on the validation and signing sides.
        var secretKeyBytes = JwtSigning.ResolveSymmetricKeyBytes(jwtOptions.SecretKey);
        if (secretKeyBytes.Length < 32)
            throw new ArgumentException(
                "Jwt:SecretKey must contain at least 256 bits (32 bytes) of key material.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(jwtOptions.NameClaimType))
            throw new ArgumentException("Jwt:NameClaimType must be a non-empty exact wire claim type.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(jwtOptions.RoleClaimType))
            throw new ArgumentException("Jwt:RoleClaimType must be a non-empty exact wire claim type.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(jwtOptions.Issuer))
            throw new ArgumentException(
                "Jwt:Issuer is required - a missing issuer never produces valid tokens, so the host is broken either way; " +
                "fail here at registration rather than rejecting every request at runtime.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(jwtOptions.Audience))
            throw new ArgumentException(
                "Jwt:Audience is required - audience validation is part of the local scheme's contract, not an optional extra.",
                nameof(configuration));
        if (jwtOptions.Issuer.Any(char.IsControl) || jwtOptions.Audience.Any(char.IsControl))
            throw new ArgumentException("Jwt issuer and audience cannot contain control characters.", nameof(configuration));
        ValidateDenylistKeyPosture(jwtOptions.CheckDenylist, jwtOptions.DenylistCheckJti,
            jwtOptions.DenylistSubjectClaimType, "Jwt", jwtOptions.CheckRevocationEpoch);
        if (jwksOptions is not null)
            ValidateDenylistKeyPosture(jwksOptions.CheckDenylist, jwksOptions.DenylistCheckJti,
                jwksOptions.DenylistSubjectClaimType, "AuthServer", jwksOptions.CheckRevocationEpoch);
        if ((jwtOptions.CheckDenylist || jwksOptions?.CheckDenylist == true)
            && !services.Any(d => d.ServiceType == typeof(PubSoft.Security.ITokenDenylist)))
            throw new InvalidOperationException(
                "CheckDenylist requires a registered ITokenDenylist; register it (e.g. AddPubSoftMemoryTokenDenylist or AddPubSoftRedisTokenDenylist) before AddPubSoftDualJwtAuthentication.");
        if ((jwtOptions.CheckRevocationEpoch || jwksOptions?.CheckRevocationEpoch == true)
            && !services.Any(d => d.ServiceType == typeof(PubSoft.Security.ISubjectRevocationEpochStore)))
            throw new InvalidOperationException(
                "CheckRevocationEpoch requires a registered ISubjectRevocationEpochStore; register it (e.g. AddPubSoftMemorySubjectRevocationEpochStore or AddPubSoftRedisSubjectRevocationEpochStore) before AddPubSoftDualJwtAuthentication.");

        services.AddSingleton<PubSoft.Monitoring.IStartupDiagnostics>(new DualJwtLocalStartupDiagnostics(jwtOptions));

        var baseKey = new SymmetricSecurityKey(secretKeyBytes);
        if (!string.IsNullOrWhiteSpace(jwtOptions.SymmetricKeyId))
            baseKey.KeyId = jwtOptions.SymmetricKeyId;
        var hasClientKeyProvider = services.Any(d => d.ServiceType == typeof(IClientSigningKeyProvider));
        var authBuilder = services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme);

        authBuilder.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtOptions.Issuer,
                ValidAudience = jwtOptions.Audience,
                ValidAlgorithms = ["HS256"],
                // kid pinning semantics: a token without a kid uses the single shared key; a token
                // carrying one must match the pinned key id exactly when SymmetricKeyId is configured,
                // while the unpinned legacy posture ignores the header (one key, no selection ambiguity).
                IssuerSigningKeyResolver = hasClientKeyProvider
                    ? null
                    : (_, _, keyId, _) => string.IsNullOrWhiteSpace(keyId)
                        ? [baseKey]
                        : baseKey.KeyId is null || string.Equals(baseKey.KeyId, keyId, System.StringComparison.Ordinal)
                            ? [baseKey]
                            : Array.Empty<SecurityKey>(),
                ClockSkew = TimeSpan.FromMinutes(1),
                NameClaimType = jwtOptions.NameClaimType,
                RoleClaimType = jwtOptions.RoleClaimType,
            };
            if (jwtOptions.CheckDenylist || jwtOptions.CheckRevocationEpoch)
                options.Events = JwtDenylistEvents.Create(
                    jwtOptions.DenylistCheckJti, jwtOptions.DenylistSubjectClaimType, jwtOptions.DenylistSubjectKeyPrefix,
                    jwtOptions.CheckDenylist, jwtOptions.CheckRevocationEpoch);

            if (hasAuthServer)
            {
                var allowedAuthServerAlgorithms = jwksOptions!.AllowedAlgorithms;
                options.ForwardDefaultSelector = ctx =>
                {
                    var authHeader = ctx.Request.Headers.Authorization.ToString();
                    if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                        return JwtBearerDefaults.AuthenticationScheme;
                    var token = authHeader["Bearer ".Length..].Trim();
                    var parts = token.Split('.');
                    if (parts.Length < 2) return JwtBearerDefaults.AuthenticationScheme;
                    try
                    {
                        var headerJson = Encoding.UTF8.GetString(Convert.FromBase64String(PadBase64(parts[0])));
                        using var doc = JsonDocument.Parse(headerJson);
                        if (doc.RootElement.TryGetProperty("alg", out var alg)
                            && alg.GetString() is { } algorithm
                            && allowedAuthServerAlgorithms.Contains(algorithm, StringComparer.Ordinal))
                            return AuthServerScheme;
                    }
                    catch { /* pubsoft:exempt PUBSOFT041 "unparseable JWT header falls back to the default scheme" */ }
                    return JwtBearerDefaults.AuthenticationScheme;
                };
            }
        });

        if (hasClientKeyProvider)
        {
            // Resolved through the host container - the provider lives in DI. Register it
            // before AddPubSoftDualJwtAuthentication; cid-less tokens fall back to SecretKey.
            services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
                .Configure<IClientSigningKeyProvider>((options, clientKeys) =>
                {
                    options.TokenValidationParameters ??= new TokenValidationParameters();
                    options.TokenValidationParameters.IssuerSigningKeyResolver = (_, securityToken, keyId, _) =>
                    {
                        // Bearer handler hands JsonWebToken by default; JwtSecurityToken appears
                        // only with UseSecurityTokenValidators = true - read the cid from either.
                        var clientId = securityToken switch
                        {
                            JwtSecurityToken jwt => jwt.Claims
                                .FirstOrDefault(c => string.Equals(c.Type, jwtOptions.ClientIdClaimType, System.StringComparison.Ordinal))
                                ?.Value,
                            Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jwt2
                                when jwt2.TryGetClaim(jwtOptions.ClientIdClaimType, out var claim) => claim.Value,
                            _ => null
                        };
                        if (!string.IsNullOrEmpty(clientId))
                        {
                            var key = clientKeys.GetSigningKeyAsync(clientId, CancellationToken.None).AsTask().GetAwaiter().GetResult(); // pubsoft:exempt PUBSOFT017 "intentional sync bridge - callback is sync by contract"
                            return key is null ? Array.Empty<SecurityKey>() : new SecurityKey[] { key.SecurityKey };
                        }
                        // The shared-key fallback carries the same kid pinning semantics as the
                        // pure shared-key path - pinning is a property of the key, not of the resolution mode.
                        return string.IsNullOrWhiteSpace(keyId)
                            ? new SecurityKey[] { baseKey }
                            : baseKey.KeyId is null || string.Equals(baseKey.KeyId, keyId, System.StringComparison.Ordinal)
                                ? new SecurityKey[] { baseKey }
                                : Array.Empty<SecurityKey>();
                    };
                });
        }

        if (hasAuthServer && jwksOptions is not null)
        {
            authBuilder.AddJwtBearer(AuthServerScheme);
            // Resolved through the host container when JwtBearerOptions are created -
            // building a second provider here would split singleton/cache/disposal lifetimes.
            services.AddOptions<JwtBearerOptions>(AuthServerScheme)
                .Configure<JwksKeyProvider>((options, keyProvider) =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = jwksOptions.Issuer,
                        ValidateAudience = !string.IsNullOrWhiteSpace(jwksOptions.Audience),
                        ValidAudience = string.IsNullOrWhiteSpace(jwksOptions.Audience) ? null : jwksOptions.Audience,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidAlgorithms = jwksOptions.AllowedAlgorithms,
                        ClockSkew = TimeSpan.FromMinutes(1),
                        NameClaimType = jwksOptions.NameClaimType,
                        RoleClaimType = jwksOptions.RoleClaimType,
                        IssuerSigningKeyResolver = (_, securityToken, kid, _) =>
                        {
                            var algorithm = securityToken switch
                            {
                                JwtSecurityToken jwt => jwt.Header.Alg,
                                Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jsonWebToken => jsonWebToken.Alg,
                                _ => null
                            };
                            var key = keyProvider.ResolveSigningKeyAsync(kid ?? "", algorithm).GetAwaiter().GetResult(); // pubsoft:exempt PUBSOFT017 "intentional sync bridge - callback is sync by contract"
                            return key is null ? Array.Empty<SecurityKey>() : new[] { key };
                        },
                    };
                    if (jwksOptions.CheckDenylist || jwksOptions.CheckRevocationEpoch)
                        options.Events = JwtDenylistEvents.Create(
                            jwksOptions.DenylistCheckJti, jwksOptions.DenylistSubjectClaimType, jwksOptions.DenylistSubjectKeyPrefix,
                            jwksOptions.CheckDenylist, jwksOptions.CheckRevocationEpoch);
                });
        }

        return services;
    }

    private static JwksOptions BindJwksOptions(IConfiguration section)
    {
        // ConfigurationBinder appends array values to a pre-populated default. Start the array
        // empty, bind, then apply the RS256 default only when no algorithm was configured so
        // explicit duplicate entries remain visible to validation.
        var options = new JwksOptions { AllowedAlgorithms = [] };
        section.Bind(options);
        if (options.AllowedAlgorithms.Length == 0)
            options.AllowedAlgorithms = [SecurityAlgorithms.RsaSha256];
        return options;
    }

    private static JwksOptions CompleteJwksOptions(JwksOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.JwksUri) || string.IsNullOrWhiteSpace(options.Issuer))
            return options;
        if (!Uri.TryCreate(options.Issuer, UriKind.Absolute, out _))
            throw new InvalidOperationException("AuthServer:Issuer must be an absolute URI when AuthServer:JwksUri is omitted.");
        options.JwksUri = JwksUriHelpers.Normalize(options.Issuer).AbsoluteUri;
        return options;
    }

    private static void ValidateDenylistKeyPosture(
        bool checkDenylist, bool denylistCheckJti, string? denylistSubjectClaimType, string section,
        bool checkRevocationEpoch = false)
    {
        if (!checkDenylist && denylistCheckJti)
            throw new InvalidOperationException(
                section + ":DenylistCheckJti has no effect without " +
                section + ":CheckDenylist = true - the jti derivation only runs as part of the denylist check. " +
                "Enable CheckDenylist or remove the dead configuration.");
        if (!checkDenylist && !checkRevocationEpoch && !string.IsNullOrWhiteSpace(denylistSubjectClaimType))
            throw new InvalidOperationException(
                section + ":DenylistSubjectClaimType has no effect without CheckDenylist or CheckRevocationEpoch - " +
                "the subject key derivation only runs as part of those checks. Enable one of them or remove the dead configuration.");
        if (checkRevocationEpoch && string.IsNullOrWhiteSpace(denylistSubjectClaimType))
            throw new InvalidOperationException(
                section + ":CheckRevocationEpoch requires " + section + ":DenylistSubjectClaimType - the epoch is keyed " +
                "by the same derived subject key family (DenylistSubjectKeyPrefix + exact claim value); " +
                "without a subject claim type there is no key to check.");
    }

    private static void ValidateJwksOptions(JwksOptions options)
    {
        options.AllowedAlgorithms = JwtAsymmetricAlgorithmPolicy.Validate(
            options.AllowedAlgorithms, nameof(options.AllowedAlgorithms));
        if (options.CacheMinutes <= 0)
            throw new InvalidOperationException("AuthServer:CacheMinutes must be a positive number of minutes.");
        if (options.FetchTimeoutSeconds <= 0)
            throw new InvalidOperationException("AuthServer:FetchTimeoutSeconds must be a positive number of seconds.");
        if (options.FailureCacheSeconds < 0)
            throw new InvalidOperationException("AuthServer:FailureCacheSeconds cannot be negative (0 disables negative caching).");
        if (!Uri.TryCreate(options.JwksUri, UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, System.StringComparison.Ordinal) && !IsLoopbackHost(uri.Host) && !options.AllowInsecureJwksUri))
            throw new InvalidOperationException(
                "AuthServer:JwksUri must be an absolute https URI (loopback hosts are permitted for development); " +
                "set AuthServer:AllowInsecureJwksUri = true to allow plaintext metadata on other hosts.");
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("AuthServer:JwksUri must not contain user info or a fragment.");
        if (string.IsNullOrWhiteSpace(options.Audience) && !options.AllowUnvalidatedAudience)
            throw new InvalidOperationException(
                "AuthServer:Audience is required. Configure the exact audience, or set " +
                "AuthServer:AllowUnvalidatedAudience = true only as a deliberate compatibility escape hatch.");
        if (options.Audience.Any(char.IsControl))
            throw new InvalidOperationException("AuthServer:Audience cannot contain control characters.");
        if (string.IsNullOrWhiteSpace(options.NameClaimType))
            throw new InvalidOperationException("AuthServer:NameClaimType must be a non-empty exact wire claim type.");
        if (string.IsNullOrWhiteSpace(options.RoleClaimType))
            throw new InvalidOperationException("AuthServer:RoleClaimType must be a non-empty exact wire claim type.");
    }

    private static bool IsLoopbackHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || host is "127.0.0.1" or "::1" or "[::1]";

    private static string PadBase64(string base64) =>
        base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=')
            .Replace('-', '+')
            .Replace('_', '/');
}
