using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt;
using PubSoft.Authentication.Jwt.AspNetCore;
using PubSoft.Monitoring;
using PubSoft.Security;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class DualJwtWaveTests
{
    private const string Issuer = "https://id.test";
    private const string LocalIssuer = "local-issuer";

    [Fact]
    public void AuthServerSchemeValidatesConfiguredAudience()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = Issuer,
            ["Jwt:Audience"] = "api-aud",
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:Audience"] = "expected-aud",
        });

        var options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(DualJwtAuthenticationExtensions.AuthServerScheme);

        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.Equal("expected-aud", options.TokenValidationParameters.ValidAudience);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.Equal(Issuer, options.TokenValidationParameters.ValidIssuer);
        Assert.NotNull(options.TokenValidationParameters.IssuerSigningKeyResolver);
    }

    [Fact]
    public void MissingAuthServerAudienceFailsClosedByDefault()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
        });
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public void LocalDenylistKeyOptionsWithoutCheckDenylistFailAtRegistration()
    {
        foreach (var (key, value) in new[]
        {
            ("Jwt:DenylistCheckJti", "true"),
            ("Jwt:DenylistSubjectClaimType", "uid"),
        })
        {
            var config = BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = new string('k', 48),
                ["Jwt:Issuer"] = "issuer",
                ["Jwt:Audience"] = "audience",
                [key] = value,
            });
            var services = new ServiceCollection();

            var ex = Assert.Throws<InvalidOperationException>(
                () => services.AddPubSoftDualJwtAuthentication(config));
            Assert.Contains("CheckDenylist", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AuthServerDenylistKeyOptionsWithoutCheckDenylistFailAtRegistration()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["Jwt:Issuer"] = "issuer",
            ["Jwt:Audience"] = "audience",
            ["AuthServer:AllowUnvalidatedAudience"] = "true",
            ["AuthServer:DenylistCheckJti"] = "true",
        });
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddPubSoftDualJwtAuthentication(config));
        Assert.Contains("AuthServer", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DenylistKeyOptionsRegisterCleanlyWhenCheckDenylistIsEnabled()
    {
        var services = new ServiceCollection();
        services.AddPubSoftMemoryTokenDenylist();
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["Jwt:Issuer"] = "issuer",
            ["Jwt:Audience"] = "audience",
            ["Jwt:CheckDenylist"] = "true",
            ["Jwt:DenylistCheckJti"] = "true",
            ["Jwt:DenylistSubjectClaimType"] = "uid",
        });

        services.AddPubSoftDualJwtAuthentication(config);
    }

    [Fact]
    public void AuthServerSchemeSkipsAudienceOnlyWithExplicitOptIn()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:AllowUnvalidatedAudience"] = "true",
        });

        var options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(DualJwtAuthenticationExtensions.AuthServerScheme);

        Assert.False(options.TokenValidationParameters.ValidateAudience);
        Assert.True(provider.GetRequiredService<IOptions<JwksOptions>>().Value.AllowUnvalidatedAudience);
    }

    [Fact]
    public void SchemesPinTheirExpectedAlgorithms()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
        });
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();

        var authServer = monitor.Get(DualJwtAuthenticationExtensions.AuthServerScheme);
        Assert.Equal(new[] { "RS256" }, authServer.TokenValidationParameters.ValidAlgorithms);

        var bearer = monitor.Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.Equal(new[] { "HS256" }, bearer.TokenValidationParameters.ValidAlgorithms);
        Assert.True(bearer.TokenValidationParameters.ValidateAudience);
    }

    [Fact]
    public void BothSchemesDisableInboundMappingAndUseConfiguredExactClaimTypes()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
        });
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();

        foreach (var scheme in new[] { JwtBearerDefaults.AuthenticationScheme, DualJwtAuthenticationExtensions.AuthServerScheme })
        {
            var options = monitor.Get(scheme);
            Assert.False(options.MapInboundClaims);
            Assert.Equal("name", options.TokenValidationParameters.NameClaimType);
            Assert.Equal("role", options.TokenValidationParameters.RoleClaimType);
            Assert.Null(options.TokenValidationParameters.NameClaimTypeRetriever);
            Assert.Null(options.TokenValidationParameters.RoleClaimTypeRetriever);
        }
    }

    [Fact]
    public void ConfiguredIdentityClaimTypesFlowIntoBothSchemes()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["Jwt:NameClaimType"] = "sub",
            ["Jwt:RoleClaimType"] = "groups",
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:NameClaimType"] = "preferred_username",
            ["AuthServer:RoleClaimType"] = "roles",
        });
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();

        var local = monitor.Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        Assert.Equal("sub", local.NameClaimType);
        Assert.Equal("groups", local.RoleClaimType);
        var authServer = monitor.Get(DualJwtAuthenticationExtensions.AuthServerScheme).TokenValidationParameters;
        Assert.Equal("preferred_username", authServer.NameClaimType);
        Assert.Equal("roles", authServer.RoleClaimType);

        var projected = provider.GetRequiredService<IOptions<JwksOptions>>().Value;
        Assert.Equal("preferred_username", projected.NameClaimType);
        Assert.Equal("roles", projected.RoleClaimType);
    }

    [Theory]
    [InlineData("Jwt:NameClaimType")]
    [InlineData("Jwt:RoleClaimType")]
    public void EmptyLocalIdentityClaimTypeFailsRegistration(string key)
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = LocalIssuer,
            ["Jwt:Audience"] = "local-aud",
            ["Jwt:SecretKey"] = new string('k', 48),
            [key] = "",
        });
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Theory]
    [InlineData("AuthServer:NameClaimType")]
    [InlineData("AuthServer:RoleClaimType")]
    public void EmptyAuthServerIdentityClaimTypeFailsRegistration(string key)
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = LocalIssuer,
            ["Jwt:Audience"] = "local-aud",
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:Audience"] = "expected-aud",
            [key] = "",
        });
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Theory]
    [InlineData("name", true)]
    [InlineData(ClaimTypes.Name, false)]
    [InlineData("unique_name", false)]
    public async Task LocalSchemeSurfacesNameOnlyForTheConfiguredClaimType(string nameType, bool surfaced)
    {
        var secret = new string('k', 48);
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        });
        var bearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { [nameType] = "alice" }, TimeSpan.FromMinutes(5));

        var result = await new JsonWebTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);
        var legacyResult = await new JwtSecurityTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);

        Assert.True(result.IsValid, result.Exception?.ToString());
        Assert.True(legacyResult.IsValid, legacyResult.Exception?.ToString());
        foreach (var claimsIdentity in new[] { result.ClaimsIdentity, legacyResult.ClaimsIdentity })
        {
            // The wire claim is always preserved exactly; only the configured type drives presentation.
            Assert.Contains(claimsIdentity.Claims, claim => claim.Type == nameType && claim.Value == "alice");
            Assert.Equal(surfaced ? "alice" : null, claimsIdentity.Name);
        }
    }

    [Theory]
    [InlineData("role", true)]
    [InlineData(ClaimTypes.Role, false)]
    [InlineData("roles", false)]
    public async Task LocalSchemeSurfacesRolesOnlyForTheConfiguredClaimType(string roleType, bool surfaced)
    {
        var secret = new string('k', 48);
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        });
        var bearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { [roleType] = "admin" }, TimeSpan.FromMinutes(5));

        var result = await new JsonWebTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);
        var legacyResult = await new JwtSecurityTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);

        Assert.True(result.IsValid, result.Exception?.ToString());
        Assert.True(legacyResult.IsValid, legacyResult.Exception?.ToString());
        foreach (var claimsIdentity in new[] { result.ClaimsIdentity, legacyResult.ClaimsIdentity })
        {
            var principal = new ClaimsPrincipal(claimsIdentity);
            Assert.Contains(claimsIdentity.Claims, claim => claim.Type == roleType && claim.Value == "admin");
            Assert.Equal(surfaced, principal.IsInRole("admin"));
            Assert.False(principal.IsInRole("missing-role"));
        }
    }

    [Fact]
    public async Task LocalSchemeTreatsDialectClaimsAsDistinctWireFactsWhenTokenMixesShapes()
    {
        var secret = new string('k', 48);
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        });
        var bearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string>
            {
                ["name"] = "alice",
                [ClaimTypes.Name] = "long-alice",
                ["unique_name"] = "legacy-alice",
                ["role"] = "admin",
                [ClaimTypes.Role] = "long-admin",
                ["roles"] = "plural-admin",
            }, TimeSpan.FromMinutes(5));

        var result = await new JsonWebTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);

        Assert.True(result.IsValid, result.Exception?.ToString());
        var principal = new ClaimsPrincipal(result.ClaimsIdentity);
        // Every dialect claim survives as its own wire fact; only the configured `name`/`role`
        // types drive presentation. Other families are data, not aliases.
        Assert.Equal("alice", principal.Identity?.Name);
        Assert.True(principal.IsInRole("admin"));
        Assert.False(principal.IsInRole("long-admin"));
        Assert.False(principal.IsInRole("plural-admin"));
        Assert.Equal("long-alice", principal.FindFirst(ClaimTypes.Name)?.Value);
        Assert.Equal("legacy-alice", principal.FindFirst("unique_name")?.Value);
        Assert.Equal("plural-admin", principal.FindFirst("roles")?.Value);
    }

    [Fact]
    public async Task SubjectTenantAndLegacyIdClaimsKeepExactWireNames()
    {
        var secret = new string('k', 48);
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        });
        var bearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string>
            {
                ["sub"] = "42",
                ["tid"] = "7",
                ["nameid"] = "41",
            }, TimeSpan.FromMinutes(5));

        var result = await new JsonWebTokenHandler { MapInboundClaims = bearer.MapInboundClaims }
            .ValidateTokenAsync(token, bearer.TokenValidationParameters);

        Assert.True(result.IsValid, result.Exception?.ToString());
        Assert.Equal("42", result.ClaimsIdentity.FindFirst("sub")?.Value);
        Assert.Equal("7", result.ClaimsIdentity.FindFirst("tid")?.Value);
        Assert.Equal("41", result.ClaimsIdentity.FindFirst("nameid")?.Value);
        // The pre-fix inbound mapping rewrote all three into long .NET URIs; those rewritten
        // copies must no longer appear. Hosts configure subject/tenant resolution against the
        // exact wire names instead.
        Assert.Null(result.ClaimsIdentity.FindFirst(ClaimTypes.NameIdentifier));
        Assert.Null(result.ClaimsIdentity.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid"));
    }

    // ── local registration validation: fail loud at startup, not silent 401s at runtime ──

    [Theory]
    [InlineData("Jwt:Issuer")]
    [InlineData("Jwt:Audience")]
    public void MissingLocalIssuerOrAudienceFailsRegistration(string omittedKey)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = new string('k', 48),
        };
        values.Remove(omittedKey);
        var services = new ServiceCollection();

        var exception = Assert.Throws<ArgumentException>(
            () => services.AddPubSoftDualJwtAuthentication(BuildConfig(values)));
        Assert.Contains(omittedKey, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlCharactersInLocalIssuerFailRegistration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddPubSoftDualJwtAuthentication(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer\nforged",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = new string('k', 48),
        })));
    }

    // ── shared symmetric key kid pinning ──

    [Fact]
    public void UnpinnedSharedKeyAcceptsAnyKidAndEmitsRotationWarning()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
        });
        var parameters = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        // Legacy posture: with a single shared key the kid header carries no key-selection
        // information, so it is ignored - and the startup diagnostic says so loudly.
        var token = new JwtSecurityToken();
        Assert.Single(parameters.IssuerSigningKeyResolver!("", token, "arbitrary-kid", parameters));
        Assert.Single(parameters.IssuerSigningKeyResolver!("", token, null, parameters));

        var entries = provider.GetServices<IStartupDiagnostics>().SelectMany(d => d.Collect()).ToArray();
        var warning = Assert.Single(entries, e => e.Area == "jwt-local-symmetric-key-id");
        Assert.Equal(StartupDiagnosticsStatus.Warning, warning.Status);
    }

    [Fact]
    public void PinnedSharedKeyEnforcesExactKidAndSuppressesWarning()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["Jwt:SymmetricKeyId"] = "kid-a",
        });
        var parameters = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        var token = new JwtSecurityToken();
        Assert.Single(parameters.IssuerSigningKeyResolver!("", token, "kid-a", parameters));
        Assert.Empty(parameters.IssuerSigningKeyResolver!("", token, "kid-b", parameters));
        // Mirroring the ordinary bearer adapter: a kid-less token still resolves the single key;
        // pinning constrains declared kids, it does not make the header mandatory.
        Assert.Single(parameters.IssuerSigningKeyResolver!("", token, null, parameters));

        var entries = provider.GetServices<IStartupDiagnostics>().SelectMany(d => d.Collect()).ToArray();
        Assert.DoesNotContain(entries,
            e => e.Area == "jwt-local-symmetric-key-id" && e.Status == StartupDiagnosticsStatus.Warning);
    }

    [Fact]
    public async Task PinnedSharedKeyRejectsMismatchedKidEndToEnd()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
            ["Jwt:SymmetricKeyId"] = "kid-a",
        }));
        using var client = app.GetTestClient();
        var keyBytes = Encoding.UTF8.GetBytes(secret);

        // Same key material, wrong kid header: the signature itself is valid - only the pin rejects it.
        using var mismatchedKey = JwtSigning.ImportSymmetricKey("kid-b", keyBytes);
        var mismatchedToken = JwtSigning.CreateAccessToken(mismatchedKey, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", mismatchedToken);
        using var mismatchedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, mismatchedResponse.StatusCode);

        using var pinnedKey = JwtSigning.ImportSymmetricKey("kid-a", keyBytes);
        var pinnedToken = CreateProbeToken(pinnedKey, "local-issuer", "local-api", "name", "role");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pinnedToken);
        using var pinnedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, pinnedResponse.StatusCode);
    }

    // ── token denylist integration ──

    [Theory]
    [InlineData("Jwt:CheckDenylist")]
    [InlineData("AuthServer:CheckDenylist")]
    public void CheckDenylistRequiresRegisteredDenylist(string key)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:Audience"] = "expected-aud",
            [key] = "true",
        });

        Assert.Throws<InvalidOperationException>(() => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public void CheckDenylistWiresTokenValidatedEventsOnBothSchemes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddPubSoftMemoryTokenDenylist();
        services.AddPubSoftDualJwtAuthentication(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = new string('k', 48),
            ["Jwt:CheckDenylist"] = "true",
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:Audience"] = "expected-aud",
            ["AuthServer:CheckDenylist"] = "true",
        }));
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();

        Assert.NotNull(monitor.Get(JwtBearerDefaults.AuthenticationScheme).Events);
        Assert.NotNull(monitor.Get(DualJwtAuthenticationExtensions.AuthServerScheme).Events);
    }

    [Fact]
    public async Task DeniedLocalTokenIsRejectedWhileValidTokensPass()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = secret,
                ["Jwt:CheckDenylist"] = "true",
            }),
            services => services.AddPubSoftMemoryTokenDenylist());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        var deniedToken = CreateProbeToken(key, "local-issuer", "local-api", "name", "role");
        await denylist.DenyAsync(
            new TokenDenyEntry(TokenDenyIds.ForToken(deniedToken), "42", DateTimeOffset.UtcNow.AddMinutes(10), "compromised"),
            TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deniedToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        // A distinct subject mints a distinct compact token - same-claims tokens are byte-identical
        // and would share the denylist hash.
        var validToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "43", ["name"] = "bob", ["role"] = "admin" },
            TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", validToken);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task DeniedAuthServerTokenIsRejectedWhileValidTokensPass()
    {
        using var key = JwtSigning.CreateRsaKey("auth-key");
        var jwks = JsonSerializer.Serialize(JwtSigning.ExportJwks(key), JsonSerializerOptions.Web);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = new string('k', 48),
                ["AuthServer:Issuer"] = Issuer,
                ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
                ["AuthServer:Audience"] = "expected-aud",
                ["AuthServer:CheckDenylist"] = "true",
            }),
            services =>
            {
                services.AddSingleton<IHttpClientFactory>(new TestHttpClientFactory(new SwapHandler(jwks)));
                services.AddPubSoftMemoryTokenDenylist();
            });
        using var client = app.GetTestClient();
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        var deniedToken = CreateProbeToken(key, Issuer, "expected-aud", "name", "role");
        await denylist.DenyAsync(
            new TokenDenyEntry(TokenDenyIds.ForToken(deniedToken), "42", DateTimeOffset.UtcNow.AddMinutes(10), "compromised"),
            TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deniedToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        var validToken = JwtSigning.CreateAccessToken(key, Issuer, "expected-aud",
            new Dictionary<string, string> { ["sub"] = "43", ["name"] = "bob", ["role"] = "admin" },
            TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", validToken);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    // ── denylist key derivation: token hash / jti / subject keys ──

    [Fact]
    public async Task DeniedJtiPassesWhenJtiKeysAreNotEnabled()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(
            BuildConfig(DenylistConfig(secret)),
            services => services.AddPubSoftMemoryTokenDenylist());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        // The hash-only default does not interpret claims: a denied jti entry is inert
        // until the host explicitly opts into jti keys.
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42", ["jti"] = "jwt-id-1" }, TimeSpan.FromMinutes(5));
        await denylist.DenyAsync(
            new TokenDenyEntry("jwt-id-1", null, DateTimeOffset.UtcNow.AddMinutes(10), "issuance revoked"),
            TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DeniedJtiIsRejectedWhenJtiKeysEnabled()
    {
        var secret = new string('k', 48);
        var config = DenylistConfig(secret);
        config["Jwt:DenylistCheckJti"] = "true";
        await using var app = await StartProbeAppAsync(
            BuildConfig(config),
            services => services.AddPubSoftMemoryTokenDenylist());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        var deniedToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42", ["jti"] = "jwt-id-1" }, TimeSpan.FromMinutes(5));
        await denylist.DenyAsync(
            new TokenDenyEntry("jwt-id-1", null, DateTimeOffset.UtcNow.AddMinutes(10), "issuance revoked"),
            TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deniedToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        // A different issuance of the same subject carries a different jti and stays valid -
        // per-issuance revocation must not overreach into the whole subject.
        var otherIssuance = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42", ["jti"] = "jwt-id-2" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherIssuance);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task DeniedSubjectKeyRevokesEveryTokenOfThatSubject()
    {
        var secret = new string('k', 48);
        var config = DenylistConfig(secret);
        config["Jwt:DenylistSubjectClaimType"] = "uid";
        await using var app = await StartProbeAppAsync(
            BuildConfig(config),
            services => services.AddPubSoftMemoryTokenDenylist());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        // Whole-subject revocation: deny sub:42 once and even a token minted after the
        // entry - never seen before - is rejected. This is the semantic a raw token hash
        // can never express.
        await denylist.DenyAsync(
            new TokenDenyEntry("sub:42", null, DateTimeOffset.UtcNow.AddMinutes(10), "password changed"),
            TestContext.Current.CancellationToken);
        var freshToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "x", ["uid"] = "42", ["name"] = "alice" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", freshToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        var otherSubject = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "x", ["uid"] = "43", ["name"] = "bob" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherSubject);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task SubjectKeyPrefixIsConfigurable()
    {
        var secret = new string('k', 48);
        var config = DenylistConfig(secret);
        config["Jwt:DenylistSubjectClaimType"] = "sub";
        config["Jwt:DenylistSubjectKeyPrefix"] = "account:";
        await using var app = await StartProbeAppAsync(
            BuildConfig(config),
            services => services.AddPubSoftMemoryTokenDenylist());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var denylist = app.Services.GetRequiredService<ITokenDenylist>();

        // The default sub: namespace does not collide with the configured account: namespace.
        await denylist.DenyAsync(
            new TokenDenyEntry("sub:42", null, DateTimeOffset.UtcNow.AddMinutes(10), "wrong namespace"),
            TestContext.Current.CancellationToken);
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var wrongNamespaceResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, wrongNamespaceResponse.StatusCode);

        await denylist.DenyAsync(
            new TokenDenyEntry("account:42", null, DateTimeOffset.UtcNow.AddMinutes(10), "right namespace"),
            TestContext.Current.CancellationToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);
    }

    private static Dictionary<string, string?> DenylistConfig(string secret)
        => new()
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
            ["Jwt:CheckDenylist"] = "true",
        };

    [Fact]
    public async Task LocalBearerPipelineSurfacesConfiguredClaimsAndPreservesWireNames()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = CreateProbeToken(key, "local-issuer", "local-api", "name", "role");

        await AssertCanonicalProbeShapeAsync(client, token, "local canonical shape");
    }

    [Fact]
    public async Task LocalBearerPipelineReadsEveryValueOfJsonArrayRoles()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();
        var token = CreateArrayRoleToken(secret, "local-issuer", "local-api", "role");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        // Both array elements must materialize as role values - recognizing only the first
        // would silently drop the rest of the issuer's role assignment.
        Assert.True(document.RootElement.GetProperty("inRole").GetBoolean());
        Assert.True(document.RootElement.GetProperty("inOps").GetBoolean());
        Assert.Equal("42", document.RootElement.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task ArrayRolesUnderAnUnconfiguredClaimTypeDoNotDriveAuthorization()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();
        // `roles` is a distinct wire claim type, not an alias of the configured `role`.
        var token = CreateArrayRoleToken(secret, "local-issuer", "local-api", "roles");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.False(document.RootElement.GetProperty("inRole").GetBoolean());
        Assert.False(document.RootElement.GetProperty("inOps").GetBoolean());

        using var roleResponse = await client.GetAsync("/role-probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, roleResponse.StatusCode);
    }

    [Fact]
    public async Task HostConfiguredPluralRolesClaimTypeDrivesAuthorization()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = secret,
                ["Jwt:RoleClaimType"] = "roles",
            }));
        using var client = app.GetTestClient();
        var token = CreateArrayRoleToken(secret, "local-issuer", "local-api", "roles");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.True(document.RootElement.GetProperty("inRole").GetBoolean());
        Assert.True(document.RootElement.GetProperty("inOps").GetBoolean());

        using var roleResponse = await client.GetAsync("/role-probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, roleResponse.StatusCode);
    }

    [Fact]
    public async Task RoleProtectedEndpointAuthorizesOnlyTheConfiguredRoleValues()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));

        var adminToken = CreateProbeToken(key, "local-issuer", "local-api", "name", "role");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var adminResponse = await client.GetAsync("/role-probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);

        var wrongRoleToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string>
            {
                ["sub"] = "42",
                ["name"] = "alice",
                ["role"] = "ops",
            }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", wrongRoleToken);
        using var wrongRoleResponse = await client.GetAsync("/role-probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRoleResponse.StatusCode);

        var noRoleToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string>
            {
                ["sub"] = "42",
                ["name"] = "alice",
            }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", noRoleToken);
        using var noRoleResponse = await client.GetAsync("/role-probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, noRoleResponse.StatusCode);
    }

    [Fact]
    public async Task MissingIdentityClaimsLeaveNameAndRolesEmptyWithoutDroppingAuthentication()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42" }, TimeSpan.FromMinutes(5));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("name").ValueKind);
        Assert.False(document.RootElement.GetProperty("inRole").GetBoolean());
        Assert.Equal("42", document.RootElement.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task AuthServerBearerPipelineSurfacesConfiguredClaimsAndPreservesWireNames()
    {
        using var key = JwtSigning.CreateRsaKey("auth-key");
        var jwks = JsonSerializer.Serialize(JwtSigning.ExportJwks(key), JsonSerializerOptions.Web);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = new string('k', 48),
                ["AuthServer:Issuer"] = Issuer,
                ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
                ["AuthServer:Audience"] = "expected-aud",
            }),
            services => services.AddSingleton<IHttpClientFactory>(
                new TestHttpClientFactory(new SwapHandler(jwks))));
        using var client = app.GetTestClient();
        var token = CreateProbeToken(key, Issuer, "expected-aud", "name", "role");

        await AssertCanonicalProbeShapeAsync(client, token, "authserver canonical shape");
    }

    [MlDsaFact]
    public void ForwardSelectorRoutesOnlyConfiguredAuthServerAlgorithms()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:AllowedAlgorithms:0"] = "RS256",
            ["AuthServer:AllowedAlgorithms:1"] = "ML-DSA-65",
        });
        var selector = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).ForwardDefaultSelector!;

        Assert.Equal(DualJwtAuthenticationExtensions.AuthServerScheme,
            selector(ContextForToken(CompactWithAlgorithm("RS256"))));
        Assert.Equal(DualJwtAuthenticationExtensions.AuthServerScheme,
            selector(ContextForToken(CompactWithAlgorithm("ML-DSA-65"))));
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme,
            selector(ContextForToken(CompactWithAlgorithm("HS256"))));
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme,
            selector(ContextForToken(CompactWithAlgorithm("ML-DSA-44"))));
    }

    [Fact]
    public void RegistrationReportsAuthServerStartupDiagnostics()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:AllowedAlgorithms:0"] = "RS256",
            ["AuthServer:AllowUnvalidatedAudience"] = "true",
        });

        var entries = provider.GetServices<IStartupDiagnostics>().SelectMany(item => item.Collect()).ToArray();

        var algorithms = Assert.Single(entries, entry => entry.Area == "jwt-authserver-algorithms");
        Assert.Equal(StartupDiagnosticsStatus.Ok, algorithms.Status);
        Assert.Contains("RS256", algorithms.Detail, StringComparison.Ordinal);
        Assert.Contains("exact kid + alg", algorithms.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(entries, entry => entry.Area == "jwt-authserver-mldsa-platform");
        var audience = Assert.Single(entries, entry => entry.Area == "jwt-authserver-audience");
        Assert.Equal(StartupDiagnosticsStatus.Warning, audience.Status);
    }

    [MlDsaFact]
    public void RegistrationReportsAuthServerMlDsaPlatformDiagnostics()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:AllowedAlgorithms:0"] = "RS256",
            ["AuthServer:AllowedAlgorithms:1"] = "ML-DSA-65",
        });

        var entries = provider.GetServices<IStartupDiagnostics>().SelectMany(item => item.Collect()).ToArray();

        var algorithms = Assert.Single(entries, entry => entry.Area == "jwt-authserver-algorithms");
        Assert.Contains("ML-DSA-65", algorithms.Detail, StringComparison.Ordinal);
        var platform = Assert.Single(entries, entry => entry.Area == "jwt-authserver-mldsa-platform");
        Assert.Equal(StartupDiagnosticsStatus.Ok, platform.Status);
    }

    [Fact]
    public void DuplicateConfiguredAuthServerAlgorithmsFailStartup()
    {
        Assert.Throws<ArgumentException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:AllowedAlgorithms:0"] = "RS256",
            ["AuthServer:AllowedAlgorithms:1"] = "RS256",
        }));
    }

    [Fact]
    public void ForwardSelectorDoesNotRouteMlDsaWithoutExplicitOptIn()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
        });
        var selector = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).ForwardDefaultSelector!;

        Assert.Equal(DualJwtAuthenticationExtensions.AuthServerScheme,
            selector(ContextForToken(CompactWithAlgorithm("RS256"))));
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme,
            selector(ContextForToken(CompactWithAlgorithm("ML-DSA-65"))));
    }

    [Fact]
    public void KeyProviderResolvesThroughHostContainer()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
        });

        // Options configuration pulls JwksKeyProvider from the real container;
        // a second BuildServiceProvider inside registration would have resolved a
        // different singleton. Resolving the options proves the DI wiring works.
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();
        _ = monitor.Get(DualJwtAuthenticationExtensions.AuthServerScheme);

        var first = provider.GetRequiredService<JwksKeyProvider>();
        var second = provider.GetRequiredService<JwksKeyProvider>();
        Assert.Same(first, second);
    }

    [Theory]
    [InlineData("http://id.test/jwks.json")]
    [InlineData("not-a-uri")]
    public void NonHttpsJwksUriFailsStartup(string jwksUri)
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = jwksUri,
            ["AuthServer:Audience"] = "expected-aud",
        });
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(
            () => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public void ShortSecretKeyFailsStartup()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 16),
        });
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(
            () => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public void LoopbackHttpJwksUriIsAllowedForDevelopment()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = LocalIssuer,
            ["Jwt:Audience"] = "local-aud",
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = "http://localhost:8080",
            ["AuthServer:JwksUri"] = "http://localhost:8080/jwks.json",
            ["AuthServer:Audience"] = "expected-aud",
        });
        var services = new ServiceCollection();

        services.AddPubSoftDualJwtAuthentication(config);

        Assert.Contains(services, d => d.ServiceType == typeof(JwksKeyProvider));
    }

    [Fact]
    public void NonPositiveCacheMinutesFailsStartup()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
            ["AuthServer:CacheMinutes"] = "0",
        });
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(
            () => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public async Task RemovedKeyIsNotAcceptedAfterJwksRefresh()
    {
        var jwksV1 = JwksJson("key1", "key2");
        var jwksV2 = JwksJson("key2");
        var handler = new SwapHandler(jwksV1);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = NewKeyProvider(handler, cache);

        var key1 = await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken);
        Assert.NotNull(key1);

        // JWKS drops key1 — once the cached set expires, the old key ID must stop resolving.
        handler.Json = jwksV2;
        cache.Remove("jwks_keys");

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.NotNull(await provider.ResolveSigningKeyAsync("key2", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeyProviderCreatesNamedClientPerJwksFetch()
    {
        var handler = new SwapHandler(JwksJson("key1"));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var factory = new TestHttpClientFactory(handler);
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions { Issuer = Issuer, JwksUri = "https://id.test/jwks.json" }),
            cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            factory);

        Assert.NotNull(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        cache.Remove("jwks_keys");
        Assert.NotNull(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));

        Assert.Equal(2, factory.CreateCount);
        Assert.All(factory.Names, name => Assert.Equal(nameof(JwksKeyProvider), name));
    }

    [Fact]
    public async Task KeyProviderInfersMissingAlgorithmMetadataForRsaAndAkp()
    {
        var rsaJson = JwksJson("rsa-key").Replace(",\"alg\":\"RS256\"", "");
        var rsaProvider = NewKeyProvider(new SwapHandler(rsaJson), new MemoryCache(new MemoryCacheOptions()));
        Assert.NotNull(await rsaProvider.ResolveSigningKeyAsync("rsa-key", SecurityAlgorithms.RsaSha256, TestContext.Current.CancellationToken));

        var akpJson = "{\"keys\":[{\"kty\":\"AKP\",\"use\":\"sig\",\"kid\":\"pq-key\",\"pub\":\""
            + Base64UrlEncoder.Encode(new byte[1952]) + "\"}]}";
        var akpProvider = new JwksKeyProvider(
            Options.Create(new JwksOptions
            {
                Issuer = Issuer,
                JwksUri = "https://id.test/jwks.json",
                AllowedAlgorithms = [SecurityAlgorithms.MlDsa65]
            }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(new SwapHandler(akpJson)));
        Assert.NotNull(await akpProvider.ResolveSigningKeyAsync("pq-key", SecurityAlgorithms.MlDsa65, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeyProviderResolvesAkpOnlyByExactAlgorithm()
    {
        var publicKey = Base64UrlEncoder.Encode(new byte[1952]);
        var json = "{\"keys\":[{\"kty\":\"AKP\",\"use\":\"sig\",\"kid\":\"pq-key\",\"alg\":\"ML-DSA-65\",\"pub\":\"" + publicKey + "\"}]}";
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions
            {
                Issuer = Issuer,
                JwksUri = "https://id.test/jwks.json",
                AllowedAlgorithms = [SecurityAlgorithms.MlDsa65]
            }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(new SwapHandler(json)));

        Assert.NotNull(await provider.ResolveSigningKeyAsync("pq-key", SecurityAlgorithms.MlDsa65, TestContext.Current.CancellationToken));
        Assert.Null(await provider.ResolveSigningKeyAsync("pq-key", SecurityAlgorithms.RsaSha256, TestContext.Current.CancellationToken));
        Assert.Null(await provider.ResolveSigningKeyAsync("missing", SecurityAlgorithms.MlDsa65, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("\"priv\":\"AA\",")]
    [InlineData("")]
    public async Task KeyProviderRejectsInvalidAkpDocuments(string privateMember)
    {
        var publicKey = privateMember.Length == 0
            ? Base64UrlEncoder.Encode(new byte[1951])
            : Base64UrlEncoder.Encode(new byte[1952]);
        var json = "{\"keys\":[{\"kty\":\"AKP\",\"use\":\"sig\",\"kid\":\"pq-key\",\"alg\":\"ML-DSA-65\"," + privateMember + "\"pub\":\"" + publicKey + "\"}]}";
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions
            {
                Issuer = Issuer,
                JwksUri = "https://id.test/jwks.json",
                AllowedAlgorithms = [SecurityAlgorithms.MlDsa65]
            }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(new SwapHandler(json)));

        Assert.Null(await provider.ResolveSigningKeyAsync("pq-key", SecurityAlgorithms.MlDsa65, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("k")]
    [InlineData("unexpected-private")]
    public async Task KeyProviderRejectsSecretAndUnknownJwkMembers(string member)
    {
        var json = JwksJson("key1");
        json = json.Insert(json.IndexOf("\"n\":", StringComparison.Ordinal), $"\"{member}\":\"AA\",");
        var provider = NewKeyProvider(new SwapHandler(json), new MemoryCache(new MemoryCacheOptions()));

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeyProviderEnforcesRemoteJwksByteCapBeforeParsing()
    {
        const int maxBytes = 256 * 1024;
        var json = JwksJson("key1");
        var exact = json + new string(' ', maxBytes - Encoding.UTF8.GetByteCount(json));
        var exactProvider = NewKeyProvider(new SwapHandler(exact), new MemoryCache(new MemoryCacheOptions()));
        Assert.NotNull(await exactProvider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));

        var oversized = json + new string(' ', maxBytes + 1 - Encoding.UTF8.GetByteCount(json));
        var oversizedProvider = NewKeyProvider(new SwapHandler(oversized), new MemoryCache(new MemoryCacheOptions()));
        Assert.Null(await oversizedProvider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeyProviderRejectsTooManyKeysAndDuplicateKeyIds()
    {
        var tooMany = NewKeyProvider(new SwapHandler(JwksJsonWithSharedKey(65)), new MemoryCache(new MemoryCacheOptions()));
        Assert.Null(await tooMany.ResolveSigningKeyAsync("key-0", TestContext.Current.CancellationToken));

        var duplicates = NewKeyProvider(new SwapHandler(JwksJson("key1", "key1")), new MemoryCache(new MemoryCacheOptions()));
        Assert.Null(await duplicates.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KeyProviderDoesNotSwallowCallerCancellation()
    {
        var provider = NewKeyProvider(new DelayedHandler(), new MemoryCache(new MemoryCacheOptions()));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.ResolveSigningKeyAsync("key1", cts.Token));
    }

    [Fact]
    public async Task KeyProviderRedactsJwksUriSecretsInFailureLogs()
    {
        var logger = new ListLogger<JwksKeyProvider>();
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions { Issuer = Issuer, JwksUri = "https://id.test/jwks.json?sig=secret-query" }),
            new MemoryCache(new MemoryCacheOptions()),
            logger,
            new TestHttpClientFactory(new ThrowingHandler()));

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        var message = Assert.Single(logger.Messages);
        Assert.Contains("https://id.test/jwks.json", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-query", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeyProviderPreservesQueryWhenDerivingWellKnownJwksPath()
    {
        var handler = new SwapHandler(JwksJson("key1"));
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions { Issuer = Issuer, JwksUri = "https://id.test/base?client=abc" }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(handler));

        Assert.NotNull(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Equal("https://id.test/base/.well-known/jwks.json?client=abc", handler.LastRequestUri?.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://user:password@id.test/jwks.json")]
    [InlineData("https://id.test/jwks.json#fragment")]
    public void JwksUriRejectsUserInfoAndFragments(string jwksUri)
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:JwksUri"] = jwksUri,
        });
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddPubSoftDualJwtAuthentication(config));
    }

    [Fact]
    public void RegistrationDerivesJwksUriIntoRuntimeOptionsWhenOmitted()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('k', 48),
            ["AuthServer:Issuer"] = Issuer,
            ["AuthServer:Audience"] = "expected-aud",
        });

        var options = provider.GetRequiredService<IOptions<JwksOptions>>().Value;
        Assert.Equal("https://id.test/.well-known/jwks.json", options.JwksUri);
    }

    [Fact]
    public async Task EmptyJwksSetIsCachedForTheTtl()
    {
        var handler = new SwapHandler("{\"keys\":[]}");
        var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = NewKeyProvider(handler, cache);

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));

        // Within the TTL an empty set is served from cache — no refetch storm, and a
        // key appearing in JWKS is honored only after the cached set expires.
        var fetchCount = handler.FetchCount;
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Equal(fetchCount, handler.FetchCount);

        handler.Json = JwksJson("key1");
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        cache.Remove("jwks_keys");
        Assert.NotNull(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FailedJwksFetchIsNegativeCachedInsteadOfRefetchingPerToken()
    {
        // Pre-fix: every presented token triggered a fresh outbound fetch while the JWKS
        // endpoint was down - a outage amplifier. The failure now resolves as "no keys"
        // (same fail-closed outcome) from a short negative cache entry.
        var handler = new CountingThrowingHandler();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = NewKeyProvider(handler, cache);

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.FetchCount);
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Null(await provider.ResolveSigningKeyAsync("key2", TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.FetchCount);

        // Once the negative entry expires (or is evicted) the endpoint is retried.
        cache.Remove("jwks_keys");
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.FetchCount);
    }

    [Fact]
    public async Task NegativeCachingCanBeDisabledWithZeroFailureCacheSeconds()
    {
        var handler = new CountingThrowingHandler();
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions
            {
                Issuer = Issuer,
                JwksUri = "https://id.test/jwks.json",
                FailureCacheSeconds = 0,
            }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(handler));

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.FetchCount);
    }

    [Fact]
    public async Task ConcurrentResolversCollapseIntoSingleJwksFetch()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new GatedHandler(gate, JwksJson("key1"));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = NewKeyProvider(handler, cache);

        var pending = Enumerable.Range(0, 8)
            .Select(_ => provider.ResolveSigningKeyAsync("key1", TestContext.Current.CancellationToken))
            .ToArray();
        // Let the first fetch get in flight, then release it - every concurrent resolver
        // must be served by the single-flight result rather than stampeding the endpoint.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        gate.TrySetResult(true);

        var keys = await Task.WhenAll(pending);
        Assert.All(keys, key => Assert.NotNull(key));
        Assert.Equal(1, handler.FetchCount);
    }

    [Fact]
    public async Task HungJwksEndpointTimesOutAndNegativeCaches()
    {
        // The resolver bridge passes CancellationToken.None, so the fetch timeout is the only
        // bound protecting validation threads from a hung JWKS endpoint.
        var handler = new CountingDelayedHandler();
        var provider = new JwksKeyProvider(
            Options.Create(new JwksOptions
            {
                Issuer = Issuer,
                JwksUri = "https://id.test/jwks.json",
                FetchTimeoutSeconds = 1,
            }),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(handler));

        Assert.Null(await provider.ResolveSigningKeyAsync("key1", CancellationToken.None));
        Assert.Equal(1, handler.FetchCount);
        // The timeout failure is negative-cached - follow-up resolutions do not re-enter the fetch.
        Assert.Null(await provider.ResolveSigningKeyAsync("key1", CancellationToken.None));
        Assert.Equal(1, handler.FetchCount);
    }

    private sealed class CountingThrowingHandler : HttpMessageHandler
    {
        public int FetchCount;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref FetchCount);
            throw new HttpRequestException("JWKS endpoint unavailable.");
        }
    }

    private sealed class CountingDelayedHandler : HttpMessageHandler
    {
        public int FetchCount;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref FetchCount);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class GatedHandler(TaskCompletionSource<bool> gate, string json) : HttpMessageHandler
    {
        public int FetchCount;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref FetchCount);
            await gate.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private static async Task<WebApplication> StartProbeAppAsync(
        IConfiguration configuration,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddMemoryCache();
        builder.Services.AddAuthorization();
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPubSoftDualJwtAuthentication(configuration);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/probe", (HttpContext context) => Results.Json(new
        {
            name = context.User.Identity?.Name,
            inRole = context.User.IsInRole("admin"),
            inOps = context.User.IsInRole("ops"),
            subject = context.User.FindFirst("sub")?.Value,
            tenant = context.User.FindFirst("tid")?.Value,
        })).RequireAuthorization();
        app.MapGet("/role-probe", () => Results.Ok()).RequireAuthorization(policy => policy.RequireRole("admin"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static string CreateProbeToken(
        IJwtSigningKeyMaterial key,
        string issuer,
        string audience,
        string nameType,
        string roleType)
        => JwtSigning.CreateAccessToken(key, issuer, audience,
            new Dictionary<string, string>
            {
                ["sub"] = "42",
                ["tid"] = "7",
                [nameType] = "alice",
                [roleType] = "admin",
            }, TimeSpan.FromMinutes(5));

    private static async Task AssertCanonicalProbeShapeAsync(HttpClient client, string token, string shape)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{shape}: {(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.Equal("alice", document.RootElement.GetProperty("name").GetString());
        Assert.True(document.RootElement.GetProperty("inRole").GetBoolean());
        Assert.False(document.RootElement.GetProperty("inOps").GetBoolean());
        Assert.Equal("42", document.RootElement.GetProperty("subject").GetString());
        Assert.Equal("7", document.RootElement.GetProperty("tenant").GetString());
    }

    private static string CreateArrayRoleToken(string secret, string issuer, string audience, string roleType)
        => new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", "42"),
                new Claim("name", "alice"),
                new Claim(roleType, "admin"),
                new Claim(roleType, "ops"),
            ]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        });

    private static ServiceProvider BuildProvider(Dictionary<string, string?> values)
    {
        var effectiveValues = new Dictionary<string, string?>(values, StringComparer.Ordinal);
        // Behavior-inspection tests care about scheme shape, not registration validation -
        // default a valid local issuer/audience unless the test pins its own.
        effectiveValues.TryAdd("Jwt:Issuer", LocalIssuer);
        effectiveValues.TryAdd("Jwt:Audience", "local-aud");
        var hasAuthServer = effectiveValues.ContainsKey("AuthServer:Issuer") || effectiveValues.ContainsKey("AuthServer:JwksUri");
        if (hasAuthServer
            && !effectiveValues.ContainsKey("AuthServer:Audience")
            && !effectiveValues.ContainsKey("AuthServer:AllowUnvalidatedAudience"))
            effectiveValues["AuthServer:Audience"] = "expected-aud";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddPubSoftDualJwtAuthentication(BuildConfig(effectiveValues));
        return services.BuildServiceProvider();
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static JwksKeyProvider NewKeyProvider(HttpMessageHandler handler, IMemoryCache cache)
        => new(
            Options.Create(new JwksOptions { Issuer = Issuer, JwksUri = "https://id.test/jwks.json" }),
            cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JwksKeyProvider>.Instance,
            new TestHttpClientFactory(handler));

    private class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public int CreateCount { get; private set; }
        public List<string> Names { get; } = [];

        public HttpClient CreateClient(string name)
        {
            CreateCount++;
            Names.Add(name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private static DefaultHttpContext ContextForToken(string token)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + token;
        return context;
    }

    private static string CompactWithAlgorithm(string algorithm)
    {
        var header = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(
            "{\"alg\":\"" + algorithm + "\",\"typ\":\"JWT\",\"kid\":\"key1\"}"));
        return header + ".e30.e30";
    }

    private static string JwksJsonWithSharedKey(int count)
    {
        using var rsa = RSA.Create(2048);
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        var n = Base64UrlEncoder.Encode(parameters.Modulus);
        var e = Base64UrlEncoder.Encode(parameters.Exponent);
        var keys = Enumerable.Range(0, count).Select(index =>
            $"{{\"kty\":\"RSA\",\"use\":\"sig\",\"kid\":\"key-{index}\",\"alg\":\"RS256\",\"n\":\"{n}\",\"e\":\"{e}\"}}");
        return $"{{\"keys\":[{string.Join(',', keys)}]}}";
    }

    private static string JwksJson(params string[] keyIds)
    {
        var keys = keyIds.Select(kid =>
        {
            using var rsa = RSA.Create(2048);
            var p = rsa.ExportParameters(includePrivateParameters: false);
            var n = Base64UrlEncoder.Encode(p.Modulus);
            var e = Base64UrlEncoder.Encode(p.Exponent);
            return $"{{\"kty\":\"RSA\",\"use\":\"sig\",\"kid\":\"{kid}\",\"alg\":\"RS256\",\"n\":\"{n}\",\"e\":\"{e}\"}}";
        });
        return $"{{\"keys\":[{string.Join(',', keys)}]}}";
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("JWKS endpoint unavailable.");
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private sealed class SwapHandler(string json) : HttpMessageHandler
    {
        public string Json = json;
        public int FetchCount;
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            FetchCount++;
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Json, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task RevocationEpochKillsPreEpochTokensAndSparesPostEpochOnes()
    {
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = secret,
                ["Jwt:CheckRevocationEpoch"] = "true",
                ["Jwt:DenylistSubjectClaimType"] = "uid",
            }),
            services => services.AddPubSoftMemorySubjectRevocationEpochStore());
        using var client = app.GetTestClient();
        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var epochs = app.Services.GetRequiredService<ISubjectRevocationEpochStore>();

        // mint a pre-epoch token, then revoke the subject's sessions (password change shape)
        var preEpochToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["uid"] = "42", ["name"] = "alice" }, TimeSpan.FromMinutes(5));
        await Task.Delay(1100, TestContext.Current.CancellationToken); // cross the iat second boundary
        var revocationMoment = DateTimeOffset.UtcNow;
        await epochs.SetEpochAsync("sub:42", revocationMoment, revocationMoment.AddDays(31), TestContext.Current.CancellationToken);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", preEpochToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        // a token minted after the epoch - the re-login - lives; this is the semantic the
        // permanent-ban denylist shape can never express
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        var postEpochToken = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["uid"] = "42", ["name"] = "alice" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", postEpochToken);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task AuthServerSchemeHonoursRevocationEpochs()
    {
        using var key = JwtSigning.CreateRsaKey("auth-key");
        var jwks = JsonSerializer.Serialize(JwtSigning.ExportJwks(key), JsonSerializerOptions.Web);
        await using var app = await StartProbeAppAsync(
            BuildConfig(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "local-issuer",
                ["Jwt:Audience"] = "local-api",
                ["Jwt:SecretKey"] = new string('k', 48),
                ["AuthServer:Issuer"] = Issuer,
                ["AuthServer:JwksUri"] = "https://id.test/jwks.json",
                ["AuthServer:Audience"] = "expected-aud",
                ["AuthServer:CheckRevocationEpoch"] = "true",
                ["AuthServer:DenylistSubjectClaimType"] = "uid",
            }),
            services =>
            {
                services.AddSingleton<IHttpClientFactory>(new TestHttpClientFactory(new SwapHandler(jwks)));
                services.AddPubSoftMemorySubjectRevocationEpochStore();
            });
        using var client = app.GetTestClient();
        var epochs = app.Services.GetRequiredService<ISubjectRevocationEpochStore>();

        var preEpochToken = JwtSigning.CreateAccessToken(key, Issuer, "expected-aud",
            new Dictionary<string, string> { ["uid"] = "42" }, TimeSpan.FromMinutes(5));
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        var revocationMoment = DateTimeOffset.UtcNow;
        await epochs.SetEpochAsync("sub:42", revocationMoment, revocationMoment.AddDays(31), TestContext.Current.CancellationToken);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", preEpochToken);
        using var deniedResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedResponse.StatusCode);

        // other subjects are unaffected by the epoch of 42
        var otherSubject = JwtSigning.CreateAccessToken(key, Issuer, "expected-aud",
            new Dictionary<string, string> { ["uid"] = "43" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherSubject);
        using var validResponse = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task BareSecretKeyValidatesRawUtf8SignedTokens_SigningCoherence()
    {
        // the signer/validator coherence contract end-to-end: an independent issuer signing with the raw
        // UTF-8 bytes of the shared secret (identity HS256 semantics) validates cleanly against
        // a host whose bare Jwt:SecretKey is that same text - no manual base64 re-encoding wiring
        var secret = new string('k', 48);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = secret,
        }));
        using var client = app.GetTestClient();

        using var key = JwtSigning.ImportSymmetricKey("local-key", Encoding.UTF8.GetBytes(secret));
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42", ["name"] = "alice" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Base64PrefixedSecretKeyValidatesBinaryKeyMaterial()
    {
        // full-entropy binary keys become configurable: the base64: prefix decodes to the exact
        // key bytes the issuer signed with
        var keyBytes = new byte[48];
        System.Security.Cryptography.RandomNumberGenerator.Fill(keyBytes);
        await using var app = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = "base64:" + Convert.ToBase64String(keyBytes),
        }));
        using var client = app.GetTestClient();

        using var key = JwtSigning.ImportSymmetricKey("local-key", keyBytes);
        var token = JwtSigning.CreateAccessToken(key, "local-issuer", "local-api",
            new Dictionary<string, string> { ["sub"] = "42", ["name"] = "alice" }, TimeSpan.FromMinutes(5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // negative control: the same token fails against a host configured with a different key
        var wrongBytes = new byte[48];
        System.Security.Cryptography.RandomNumberGenerator.Fill(wrongBytes);
        await using var wrongApp = await StartProbeAppAsync(BuildConfig(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "local-issuer",
            ["Jwt:Audience"] = "local-api",
            ["Jwt:SecretKey"] = "base64:" + Convert.ToBase64String(wrongBytes),
        }));
        using var wrongClient = wrongApp.GetTestClient();
        wrongClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var wrongResponse = await wrongClient.GetAsync("/probe", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);
    }
}
