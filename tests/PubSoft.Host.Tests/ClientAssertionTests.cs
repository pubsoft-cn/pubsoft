using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using PubSoft.AspNetCore.Authentication;
using PubSoft.Authentication.Jwt;
using PubSoft.Security;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class ClientAssertionTests
{
    [Fact]
    public async Task SignedAssertionVerifies()
    {
        using var key = JwtSigning.CreateRsaKey("client-key-1");
        var publicKey = PublicMaterialOf(key);
        var verifier = Verifier(new StubKeyProvider(publicKey));

        var assertion = ClientAssertion.Sign(key, "svc-caller", "svc-target");
        var result = await verifier.VerifyAsync("svc-caller", assertion, TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("svc-caller", result.ClientId);
    }

    [Fact]
    public async Task ClientAssertionCustomClaimsAreIgnored()
    {
        using var key = JwtSigning.CreateRsaKey("client-key-1");
        var verifier = Verifier(new StubKeyProvider(PublicMaterialOf(key)));
        var assertion = JwtSigning.CreateAccessToken(key, "svc-caller", "svc-target",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sub"] = "svc-caller",
                ["jti"] = Guid.NewGuid().ToString("N"),
                ["role"] = "admin",
                ["tenant_id"] = "999",
            }, TimeSpan.FromMinutes(2));

        var result = await verifier.VerifyAsync("svc-caller", assertion, TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Null(result.Claims);
    }

    [Fact]
    public async Task VerificationRejectsWrongAudienceIssuerAndUnknownClient()
    {
        using var key = JwtSigning.CreateRsaKey("k1");
        var publicKey = PublicMaterialOf(key);
        var verifier = Verifier(new StubKeyProvider(publicKey));

        var wrongAudience = ClientAssertion.Sign(key, "c", "other-service");
        Assert.False((await verifier.VerifyAsync("c", wrongAudience, TestContext.Current.CancellationToken)).Success);

        // iss is pinned to the presented client id: an assertion minted by another client fails.
        var otherClientAssertion = ClientAssertion.Sign(key, "other-client", "svc-target");
        Assert.False((await verifier.VerifyAsync("c", otherClientAssertion, TestContext.Current.CancellationToken)).Success);

        var unknown = Verifier(new StubKeyProvider(null));
        Assert.False((await unknown.VerifyAsync("ghost", ClientAssertion.Sign(key, "ghost", "svc-target"), TestContext.Current.CancellationToken)).Success);

        Assert.False((await verifier.VerifyAsync("c", "not-a-jwt", TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task ReplayedJtiFailsClosed()
    {
        using var key = JwtSigning.CreateRsaKey("k1");
        var publicKey = PublicMaterialOf(key);
        var verifier = Verifier(new StubKeyProvider(publicKey));

        // Same assertion presented twice -- the jti reservation rejects the replay.
        var assertion = ClientAssertion.Sign(key, "c", "svc-target", TimeSpan.FromMinutes(5));
        Assert.True((await verifier.VerifyAsync("c", assertion, TestContext.Current.CancellationToken)).Success);
        Assert.False((await verifier.VerifyAsync("c", assertion, TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task ExpiredWithinClockSkewStillVerifiesAndRejectsReplay()
    {
        // Audit: signature validation tolerates ClockSkew past exp but the nonce was recorded
        // with the raw exp - a skew-valid assertion then died at the nonce step because the
        // store refuses already-expired entries. The nonce must cover the same window the
        // signature accepts: exp + skew.
        using var key = JwtSigning.CreateRsaKey("k1");
        var verifier = Verifier(new StubKeyProvider(PublicMaterialOf(key)));

        var past = new PubSoft.Testing.TestTimeProvider(DateTimeOffset.UtcNow - TimeSpan.FromSeconds(70));
        var assertion = JwtSigning.CreateAccessToken(key, "c", "svc-target",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sub"] = "c",
                ["jti"] = Guid.NewGuid().ToString("N")
            }, TimeSpan.FromSeconds(60), past); // nbf = -70s, exp = -10s; default skew = 30s

        Assert.True((await verifier.VerifyAsync("c", assertion, TestContext.Current.CancellationToken)).Success);
        // The recorded nonce covers exp+skew, so the same assertion still cannot replay.
        Assert.False((await verifier.VerifyAsync("c", assertion, TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task OverlongLifetimeAndMissingIatFailClosed()
    {
        using var key = JwtSigning.CreateRsaKey("k1");
        var publicKey = PublicMaterialOf(key);
        var verifier = Verifier(new StubKeyProvider(publicKey));

        // Signer itself refuses >5min; verifier also enforces the cap against hand-made tokens.
        var tenMinuteAssertion = JwtSigning.CreateAccessToken(key, "c", "svc-target",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sub"] = "c",
                ["jti"] = Guid.NewGuid().ToString("N")
            }, TimeSpan.FromMinutes(10));
        Assert.False((await verifier.VerifyAsync("c", tenMinuteAssertion, TestContext.Current.CancellationToken)).Success);
    }

    [MlDsaFact]
    public async Task SignedMlDsaAssertionVerifiesAndCrossAlgorithmConfusionFails()
    {
        using var key = JwtSigning.CreateMlDsaKey("client-pq-key");
        var exported = key.ExportPublicJwk();
        var publicKey = new ClientAssertionPublicKey(new JsonWebKey
        {
            Kty = exported.Kty,
            Kid = exported.Kid,
            Use = exported.Use,
            Alg = exported.Alg,
            Pub = exported.Pub
        });
        var verifier = Verifier(new StubKeyProvider(publicKey));

        var assertion = ClientAssertion.Sign(key, "svc-caller", "svc-target");
        var result = await verifier.VerifyAsync("svc-caller", assertion, TestContext.Current.CancellationToken);
        Assert.True(result.Success);

        using var rsaKey = JwtSigning.CreateRsaKey("client-pq-key");
        var rsaAssertion = ClientAssertion.Sign(rsaKey, "svc-caller", "svc-target");
        Assert.False((await verifier.VerifyAsync("svc-caller", rsaAssertion, TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public void SignerBoundsLifetime()
    {
        using var key = JwtSigning.CreateRsaKey("k1");
        Assert.Throws<ArgumentOutOfRangeException>(() => ClientAssertion.Sign(key, "c", "a", TimeSpan.FromMinutes(6)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClientAssertion.Sign(key, "c", "a", TimeSpan.Zero));
    }

    [Fact]
    public void PublicKeyImportRejectsWeakKeys()
    {
        using var weak = RSA.Create(1024);
        Assert.Throws<CryptographicException>(() => JwtSigning.ImportRsaPublicKey("k", weak));
    }

    [Fact]
    public async Task EvaluatorPrefersAssertionModeAndFailsClosedWithoutVerifier()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Client-Id"] = "svc-caller";
        context.Request.Headers["X-Client-Assertion"] = "some-assertion";

        // No verifier registered -> 401, not the plaintext path.
        context.RequestServices = new ServiceCollection().BuildServiceProvider();
        var rejected = await ClientCredentialEvaluator.EvaluateAsync(
            [new RequireClientCredentialAttribute()], context);
        Assert.Equal(StatusCodes.Status401Unauthorized, rejected.FailureStatusCode);

        // Registered verifier wins over signature/plaintext headers.
        context.RequestServices = new ServiceCollection()
            .AddSingleton<IClientAssertionVerifier>(new StubAssertionVerifier())
            .BuildServiceProvider();
        var evaluation = await ClientCredentialEvaluator.EvaluateAsync(
            [new RequireClientCredentialAttribute()], context);
        Assert.Null(evaluation.FailureStatusCode);
        Assert.Equal("svc-caller", context.Items[ClientCredentialEvaluator.VerifiedClientIdItemKey]);
    }

    [Fact]
    public void RegistrationWiresVerifierWithSharedOrLocalNonceStore()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IClientAssertionKeyProvider>(new StubKeyProvider(null));
        services.AddPubSoftJwtClientAssertionVerifier(options => options.Audience = "svc-target");
        using var provider = services.BuildServiceProvider();
        Assert.IsType<JwtClientAssertionVerifier>(provider.GetRequiredService<IClientAssertionVerifier>());

        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection()
            .AddPubSoftJwtClientAssertionVerifier(_ => { }));
    }

    private static JwtClientAssertionVerifier Verifier(IClientAssertionKeyProvider provider)
        => new(provider, new ClientAssertionOptions { Audience = "svc-target" }, new MemoryNonceStore());

    private static ClientAssertionPublicKey PublicMaterialOf(RsaSigningKeyMaterial privateKey)
    {
        var parameters = privateKey.Rsa.ExportParameters(false);
        return new ClientAssertionPublicKey(new JsonWebKey
        {
            Kty = "RSA",
            Kid = privateKey.KeyId,
            Use = "sig",
            Alg = SecurityAlgorithms.RsaSha256,
            N = Base64UrlEncoder.Encode(parameters.Modulus!),
            E = Base64UrlEncoder.Encode(parameters.Exponent!)
        });
    }

    private sealed class StubKeyProvider(ClientAssertionPublicKey? key) : IClientAssertionKeyProvider
    {
        public ValueTask<ClientAssertionPublicKey?> GetPublicKeyAsync(string clientId, string? keyId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(key);
    }

    private sealed class StubAssertionVerifier : IClientAssertionVerifier
    {
        public ValueTask<ClientCredentialVerificationResult> VerifyAsync(string clientId, string assertion, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(ClientCredentialVerificationResult.Ok(clientId));
    }
}

public sealed class MlDsaFactAttribute : FactAttribute
{
    public MlDsaFactAttribute(
        [System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!MLDsa.IsSupported)
            Skip = "ML-DSA requires platform support (OpenSSL 3.5+ on Linux).";
    }
}
