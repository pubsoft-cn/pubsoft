using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using PubSoft.Authentication.Jwt;
using PubSoft.Authentication.Jwt.AspNetCore;
using PubSoft.Security;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class RevocationEpochTests
{
    private static ServiceProvider BuildEpochServices(Action<PubSoftJwtBearerOptions> configure)
    {
        var services = new ServiceCollection()
            .AddPubSoftMemorySubjectRevocationEpochStore()
            .AddLogging();
        services.AddAuthentication().AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            configure(o);
        });
        return services.BuildServiceProvider();
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task<TokenValidatedContext> RunValidatedAsync(
        ServiceProvider sp,
        Dictionary<string, string> claims,
        DateTimeOffset? mintedAt = null)
    {
        var bearerOptions = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.NotNull(bearerOptions.Events);

        // mint through a manual clock so the factory-owned iat lands where the case needs it -
        // callers cannot inject iat anymore (the factory owns issuance time)
        using var keyMaterial = JwtSigning.ImportSymmetricKey("k", new byte[32]);
        var compact = JwtSigning.CreateAccessToken(keyMaterial, "iss", "aud", claims, TimeSpan.FromHours(5),
            mintedAt is { } at ? new ManualClock(at) : null);
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));
        var principalClaims = claims.Select(pair => new Claim(pair.Key, pair.Value)).ToList();
        if (mintedAt is { } minted)
            principalClaims.Add(new Claim("iat", new DateTimeOffset(minted.UtcDateTime, TimeSpan.Zero).ToUnixTimeSeconds()
                .ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var context = new TokenValidatedContext(httpContext, scheme, bearerOptions)
        {
            Principal = new ClaimsPrincipal(new ClaimsIdentity(principalClaims, "test")),
            SecurityToken = new JsonWebToken(compact),
        };
        await bearerOptions.Events!.OnTokenValidated(context);
        return context;
    }

    private static Dictionary<string, string> SubjectClaims(string uid)
        => new() { ["uid"] = uid };

    [Fact]
    public async Task PreEpochTokenIsRejected()
    {
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var now = DateTimeOffset.UtcNow;
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", now, now.AddDays(31), TestContext.Current.CancellationToken);

        var context = await RunValidatedAsync(sp, SubjectClaims("42"), now.AddMinutes(-5));

        Assert.NotNull(context.Result);
    }

    [Fact]
    public async Task BoundaryIatExactlyAtEpochIsRejected()
    {
        // ordering inside the boundary second is unknowable - the boundary fails closed
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var now = DateTimeOffset.UtcNow;
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", now, now.AddDays(31), TestContext.Current.CancellationToken);

        var context = await RunValidatedAsync(sp, SubjectClaims("42"), now);

        Assert.NotNull(context.Result);
    }

    [Fact]
    public async Task PostEpochTokenSurvives_ReLoginLives()
    {
        // the semantic the denylist shape can never express: sessions minted after the
        // revocation moment are legitimate and must pass
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var epoch = DateTimeOffset.UtcNow.AddMinutes(-5);
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", epoch, epoch.AddDays(31), TestContext.Current.CancellationToken);

        var context = await RunValidatedAsync(sp, SubjectClaims("42"), DateTimeOffset.UtcNow);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task NoEpochForSubjectPasses()
    {
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });

        var context = await RunValidatedAsync(sp, SubjectClaims("42"));

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task MissingIatWithEpochPresentIsRejected()
    {
        // a token that cannot prove it is post-epoch never fails open
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var now = DateTimeOffset.UtcNow;
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", now, now.AddDays(31), TestContext.Current.CancellationToken);

        var context = await RunValidatedAsync(sp, new Dictionary<string, string> { ["uid"] = "42" });

        Assert.NotNull(context.Result);
    }

    [Fact]
    public async Task MissingIatWithoutEpochPasses()
    {
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });

        var context = await RunValidatedAsync(sp, new Dictionary<string, string> { ["uid"] = "42" });

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task EpochStoreUnavailableFailsClosed()
    {
        // build services without the epoch store but trick registration validation by registering then removing
        var services = new ServiceCollection()
            .AddPubSoftMemorySubjectRevocationEpochStore()
            .AddLogging();
        services.AddAuthentication().AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        // remove the store registration after the auth registration validated it
        var descriptor = services.Single(d => d.ServiceType == typeof(ISubjectRevocationEpochStore));
        services.Remove(descriptor);
        using var sp = services.BuildServiceProvider();

        var context = await RunValidatedAsync(sp, SubjectClaims("42"));

        Assert.NotNull(context.Result);
    }

    [Fact]
    public async Task OtherSubjectsUnaffectedByEpoch()
    {
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var now = DateTimeOffset.UtcNow;
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", now, now.AddDays(31), TestContext.Current.CancellationToken);

        var context = await RunValidatedAsync(sp, SubjectClaims("43"), now.AddMinutes(-10));

        Assert.Null(context.Result);
    }

    [Fact]
    public void CheckRevocationEpochWithoutSubjectClaimTypeFailsRegistration()
    {
        var ex = Assert.Throws<ArgumentException>(() => BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
        }));
        Assert.Contains("DenylistSubjectClaimType", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckRevocationEpochWithoutStoreFailsRegistration()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            var services = new ServiceCollection().AddLogging();
            services.AddAuthentication().AddPubSoftJwtBearer(o =>
            {
                o.Issuer = "iss";
                o.Audience = "aud";
                o.SymmetricKey = new byte[32];
                o.CheckRevocationEpoch = true;
                o.DenylistSubjectClaimType = "uid";
            });
        });
        Assert.Contains("ISubjectRevocationEpochStore", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SubjectClaimTypeWithOnlyEpochEnabledIsNotDeadConfiguration()
    {
        // the subject key family serves both checks - epoch-only usage must not trip the
        // dead-configuration validation that guards denylist-only keys
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        Assert.NotNull(sp);
    }

    [Fact]
    public async Task EpochOnlyWithoutDenylistDoesNotRequireDenylist()
    {
        // revocation epochs are independent infrastructure: a host running epoch-only
        // revocation must not need a token denylist registered
        using var sp = BuildEpochServices(o =>
        {
            o.CheckRevocationEpoch = true;
            o.DenylistSubjectClaimType = "uid";
        });
        var now = DateTimeOffset.UtcNow;
        var epochs = sp.GetRequiredService<ISubjectRevocationEpochStore>();
        await epochs.SetEpochAsync("sub:42", now, now.AddDays(31), TestContext.Current.CancellationToken);

        var rejected = await RunValidatedAsync(sp, SubjectClaims("42"), now.AddMinutes(-1));
        Assert.NotNull(rejected.Result);

        var passing = await RunValidatedAsync(sp, SubjectClaims("42"), now.AddMinutes(1));
        Assert.Null(passing.Result);
    }

    [Fact]
    public void DenylistSubjectClaimTypeWithNeitherCheckIsStillDeadConfiguration()
    {
        var ex = Assert.Throws<ArgumentException>(() => BuildEpochServices(o =>
        {
            o.DenylistSubjectClaimType = "uid";
        }));
        Assert.Contains("CheckDenylist or CheckRevocationEpoch", ex.Message, StringComparison.Ordinal);
    }
}
