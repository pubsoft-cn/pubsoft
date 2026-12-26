using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using PubSoft.Authentication.Jwt;
using Xunit;

namespace PubSoft.Security.Tests;

/// <summary>Token denylist: deny/check/expiry/capacity + bearer denylist wiring.</summary>
public sealed class TokenDenylistTests
{
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan span) => _now += span;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    [Fact]
    public async Task DeniedTokenReportsDeniedUntilExpiry()
    {
        var clock = new ManualClock();
        var denylist = new MemoryTokenDenylist(timeProvider: clock);
        var id = TokenDenyIds.ForToken("compact.jwt.value");

        Assert.False(await denylist.IsDeniedAsync(id, TestContext.Current.CancellationToken));
        await denylist.DenyAsync(new TokenDenyEntry(id, "subject-1", clock.GetUtcNow() + TimeSpan.FromMinutes(5), "logout"), TestContext.Current.CancellationToken);
        Assert.True(await denylist.IsDeniedAsync(id, TestContext.Current.CancellationToken));

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(await denylist.IsDeniedAsync(id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExpiredDenyEntryIsNoOp()
    {
        var clock = new ManualClock();
        var denylist = new MemoryTokenDenylist(timeProvider: clock);
        var id = TokenDenyIds.ForToken("already.expired");
        await denylist.DenyAsync(new TokenDenyEntry(id, null, clock.GetUtcNow() - TimeSpan.FromMinutes(1), null), TestContext.Current.CancellationToken);
        Assert.False(await denylist.IsDeniedAsync(id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CapacityFailsClosed()
    {
        var clock = new ManualClock();
        var denylist = new MemoryTokenDenylist(maxEntries: 1, timeProvider: clock);
        var until = clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        await denylist.DenyAsync(new TokenDenyEntry("id-1", null, until, null), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => denylist.DenyAsync(new TokenDenyEntry("id-2", null, until, null), TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task SweepFreesCapacityForLiveEntries()
    {
        var clock = new ManualClock();
        var denylist = new MemoryTokenDenylist(maxEntries: 1, timeProvider: clock);
        await denylist.DenyAsync(new TokenDenyEntry("id-old", null, clock.GetUtcNow() + TimeSpan.FromMinutes(1), null), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(2));
        await denylist.DenyAsync(new TokenDenyEntry("id-new", null, clock.GetUtcNow() + TimeSpan.FromMinutes(5), null), TestContext.Current.CancellationToken);
        Assert.True(await denylist.IsDeniedAsync("id-new", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InputBoundsAreEnforced()
    {
        var denylist = new MemoryTokenDenylist();
        await Assert.ThrowsAsync<ArgumentException>(() => denylist.IsDeniedAsync(string.Empty, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => denylist.DenyAsync(new TokenDenyEntry(new string('x', 129), null, DateTimeOffset.UtcNow.AddMinutes(1), null), TestContext.Current.CancellationToken).AsTask());
        Assert.Throws<ArgumentException>(() => TokenDenyIds.ForToken(string.Empty));
    }

    [Fact]
    public void RejectsInvalidCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryTokenDenylist(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryTokenDenylist(1_000_001));
    }

    [Fact]
    public void TokenDenyIdsProducesStableHash()
    {
        var a = TokenDenyIds.ForToken("token-value");
        var b = TokenDenyIds.ForToken("token-value");
        Assert.Equal(a, b);
        Assert.Equal(64, a.Length);
        Assert.NotEqual(TokenDenyIds.ForToken("other"), a);
    }

    [Fact]
    public void MemoryRegistrationResolvesDenylist()
    {
        var sp = new ServiceCollection().AddPubSoftMemoryTokenDenylist().BuildServiceProvider();
        Assert.IsAssignableFrom<MemoryTokenDenylist>(sp.GetRequiredService<ITokenDenylist>());
    }

    [Fact]
    public void BearerCheckDenylistRequiresRegisteredDenylist()
    {
        var builder = new ServiceCollection().AddAuthentication();
        Assert.Throws<InvalidOperationException>(() => builder.AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            o.CheckDenylist = true;
        }));
    }

    [Fact]
    public void BearerCheckDenylistAcceptsRegisteredDenylist()
    {
        var builder = new ServiceCollection()
            .AddPubSoftMemoryTokenDenylist()
            .AddAuthentication();
        var result = builder.AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            o.CheckDenylist = true;
        });
        Assert.NotNull(result);
    }

    [Fact]
    public void OrdinaryBearerDenylistKeyOptionsWithoutCheckDenylistFailAtRegistration()
    {
        var services = new ServiceCollection();
        var ex = Assert.Throws<ArgumentException>(() =>
            services.AddAuthentication().AddPubSoftJwtBearer(o =>
            {
                o.Issuer = "iss";
                o.Audience = "aud";
                o.SymmetricKey = new byte[32];
                o.DenylistSubjectClaimType = "uid";
            }));
        Assert.Contains("CheckDenylist", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrdinaryBearerDenylistKeyDerivationRejectsSubjectKeyMatches()
    {
        // Behavioral evidence for the ordinary bearer wiring - the key-derivation matrix itself
        // is covered end-to-end in DualJwtWaveTests; this proves AddPubSoftJwtBearer passes the
        // configured key options into the events it wires.
        var services = new ServiceCollection()
            .AddPubSoftMemoryTokenDenylist()
            .AddLogging();
        services.AddAuthentication().AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            o.CheckDenylist = true;
            o.DenylistCheckJti = true;
            o.DenylistSubjectClaimType = "uid";
        });
        using var sp = services.BuildServiceProvider();
        var bearerOptions = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.NotNull(bearerOptions.Events);

        var denylist = sp.GetRequiredService<ITokenDenylist>();
        await denylist.DenyAsync(
            new TokenDenyEntry("sub:42", null, DateTimeOffset.UtcNow.AddMinutes(10), "password changed"),
            TestContext.Current.CancellationToken);

        using var keyMaterial = JwtSigning.ImportSymmetricKey("k", new byte[32]);
        var compact = JwtSigning.CreateAccessToken(keyMaterial, "iss", "aud",
            new Dictionary<string, string> { ["uid"] = "42", ["jti"] = "jwt-1" }, TimeSpan.FromMinutes(5));
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));
        var context = new TokenValidatedContext(httpContext, scheme, bearerOptions)
        {
            Principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("uid", "42"), new Claim("jti", "jwt-1")], "test")),
            SecurityToken = new JsonWebToken(compact),
        };

        await bearerOptions.Events!.OnTokenValidated(context);

        Assert.NotNull(context.Result);
    }

    [Fact]
    public async Task OrdinaryBearerDenylistPassesUnmatchedKeys()
    {
        var services = new ServiceCollection()
            .AddPubSoftMemoryTokenDenylist()
            .AddLogging();
        services.AddAuthentication().AddPubSoftJwtBearer(o =>
        {
            o.Issuer = "iss";
            o.Audience = "aud";
            o.SymmetricKey = new byte[32];
            o.CheckDenylist = true;
            o.DenylistCheckJti = true;
            o.DenylistSubjectClaimType = "uid";
        });
        using var sp = services.BuildServiceProvider();
        var bearerOptions = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        using var keyMaterial = JwtSigning.ImportSymmetricKey("k", new byte[32]);
        var compact = JwtSigning.CreateAccessToken(keyMaterial, "iss", "aud",
            new Dictionary<string, string> { ["uid"] = "43", ["jti"] = "jwt-2" }, TimeSpan.FromMinutes(5));
        var httpContext = new DefaultHttpContext { RequestServices = sp };
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));
        var context = new TokenValidatedContext(httpContext, scheme, bearerOptions)
        {
            Principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("uid", "43"), new Claim("jti", "jwt-2")], "test")),
            SecurityToken = new JsonWebToken(compact),
        };

        await bearerOptions.Events!.OnTokenValidated(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task CadenceSweepReclaimsExpiredEntries()
    {
        var clock = new ManualClock();
        var denylist = new MemoryTokenDenylist(timeProvider: clock);
        var shortLived = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
        await denylist.DenyAsync(new TokenDenyEntry("id-a", null, shortLived, null), TestContext.Current.CancellationToken);
        await denylist.DenyAsync(new TokenDenyEntry("id-b", null, shortLived, null), TestContext.Current.CancellationToken);
        Assert.Equal(2, CountEntries(denylist));

        clock.Advance(TimeSpan.FromMinutes(6)); // expired AND cadence due
        await denylist.DenyAsync(new TokenDenyEntry("id-c", null, clock.GetUtcNow() + TimeSpan.FromMinutes(5), null), TestContext.Current.CancellationToken);

        Assert.Equal(1, CountEntries(denylist)); // write-cadence sweep reclaimed residue below capacity
    }

    private static int CountEntries(MemoryTokenDenylist denylist)
        => ((System.Collections.IDictionary)typeof(MemoryTokenDenylist)
            .GetField("_entries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(denylist)!).Count;
}
