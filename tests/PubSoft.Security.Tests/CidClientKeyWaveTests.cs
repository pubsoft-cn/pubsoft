using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PubSoft.Authentication.Jwt;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class CidClientKeyWaveTests
{
    private sealed class FakeClientKeys : IClientSigningKeyProvider
    {
        private readonly SymmetricSigningKeyMaterial _key = JwtSigning.ImportSymmetricKey("k-c1", System.Convert.ToBase64String(System.Linq.Enumerable.Repeat((byte)'c', 32).ToArray()));
        public ValueTask<SymmetricSigningKeyMaterial?> GetSigningKeyAsync(string clientId, CancellationToken ct = default)
            => new(clientId == "client-1" ? _key : null);
    }

    private static ServiceProvider BuildProvider(bool withClientKeys, System.Collections.Generic.Dictionary<string, string?>? extra = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        if (withClientKeys)
            services.AddSingleton<IClientSigningKeyProvider>(new FakeClientKeys());
        var values = new System.Collections.Generic.Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "iss",
            ["Jwt:Audience"] = "aud",
            ["Jwt:SecretKey"] = System.Convert.ToBase64String(System.Linq.Enumerable.Repeat((byte)'k', 32).ToArray())
        };
        if (extra is not null)
            foreach (var pair in extra)
                values[pair.Key] = pair.Value;
        services.AddPubSoftDualJwtAuthentication(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void CidTokenResolvesPerClientKey()
    {
        using var sp = BuildProvider(withClientKeys: true);
        var tvp = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        Assert.Null(tvp.IssuerSigningKey); // resolver path replaces the shared-key slot
        Assert.NotNull(tvp.IssuerSigningKeyResolver);

        var cidToken = new JwtSecurityToken(claims: [new Claim("cid", "client-1")]);
        var clientKey = Assert.Single(tvp.IssuerSigningKeyResolver!("", cidToken, null, tvp).ToArray());
        Assert.Equal("k-c1", clientKey.KeyId);

        // JsonWebToken is what the bearer handler actually hands the resolver at runtime
        var jsonWebToken = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(
            "eyJhbGciOiJIUzI1NiIsImtpZCI6ImstYzEifQ.eyJjaWQiOiJjbGllbnQtMSJ9.sig");
        var jwtKey = Assert.Single(tvp.IssuerSigningKeyResolver!("", jsonWebToken, null, tvp).ToArray());
        Assert.Equal("k-c1", jwtKey.KeyId);

        var unknownCid = new JwtSecurityToken(claims: [new Claim("cid", "nobody")]);
        Assert.Empty(tvp.IssuerSigningKeyResolver!("", unknownCid, null, tvp));

        var noCid = new JwtSecurityToken();
        Assert.Single(tvp.IssuerSigningKeyResolver!("", noCid, null, tvp)); // shared-key fallback
    }

    [Fact]
    public void WithoutClientKeyProviderSharedKeyRemains()
    {
        using var sp = BuildProvider(withClientKeys: false);
        var tvp = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        Assert.Null(tvp.IssuerSigningKey);
        Assert.NotNull(tvp.IssuerSigningKeyResolver);

        // The shared key still applies to kid-less tokens - resolution moved into the resolver
        // so kid pinning semantics can be enforced without a client key provider.
        var noKid = new JwtSecurityToken();
        Assert.Single(tvp.IssuerSigningKeyResolver!("", noKid, null, tvp));
    }

    [Fact]
    public void PinnedSharedKeyAppliesToCidLessFallbackButNotToPerClientKeys()
    {
        using var sp = BuildProvider(withClientKeys: true,
            new System.Collections.Generic.Dictionary<string, string?> { ["Jwt:SymmetricKeyId"] = "kid-a" });
        var tvp = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        // Per-client keys are selected by cid - the kid header stays informational for them.
        var cidToken = new JwtSecurityToken(claims: [new Claim("cid", "client-1")]);
        var clientKey = Assert.Single(tvp.IssuerSigningKeyResolver!("", cidToken, "unrelated-kid", tvp).ToArray());
        Assert.Equal("k-c1", clientKey.KeyId);

        // The cid-less fallback to the shared key carries the pinning: pinning is a property
        // of the key, not of the resolution mode.
        var noCid = new JwtSecurityToken();
        Assert.Single(tvp.IssuerSigningKeyResolver!("", noCid, "kid-a", tvp));
        Assert.Empty(tvp.IssuerSigningKeyResolver!("", noCid, "kid-b", tvp));
        Assert.Single(tvp.IssuerSigningKeyResolver!("", noCid, null, tvp));
    }
}
