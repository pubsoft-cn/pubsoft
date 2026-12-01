using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Authentication.Jwt;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class JwksClientAssertionKeyProviderTests
{
    [Fact]
    public async Task ResolvesRsaPublicKeyByKidAndVerifiesAssertion()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(signer)));

        var key = await provider.GetPublicKeyAsync("svc-caller", "kid-1");

        Assert.NotNull(key);
        Assert.Equal("kid-1", key.KeyId);

        // The JWK-imported public key must actually verify an assertion signed by the private key.
        using var material = MaterialOf(key);
        var assertion = ClientAssertion.Sign(signer, "svc-caller", "svc-target");
        var claims = JwtSigning.ValidateAccessToken(assertion, "svc-caller", "svc-target", material);
        Assert.Equal("svc-caller", claims["sub"]);
    }

    [Fact]
    public async Task UnknownKidAndAmbiguousSetFailClosed()
    {
        using var key1 = JwtSigning.CreateRsaKey("kid-1");
        using var key2 = JwtSigning.CreateRsaKey("kid-2");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(key1, key2)));

        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-missing"));
        // kid-less assertion against a multi-key set is ambiguous - fail closed.
        Assert.Null(await provider.GetPublicKeyAsync("c", null));
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-2"));
    }

    [Fact]
    public async Task KidLessAssertionResolvesSingleKeySet()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(signer)));

        Assert.NotNull(await provider.GetPublicKeyAsync("c", null));
    }

    [Fact]
    public async Task UnknownClientIsNegativelyCached()
    {
        var calls = 0;
        var provider = Provider(_ =>
        {
            calls++;
            return Task.FromResult<string?>(null);
        });

        Assert.Null(await provider.GetPublicKeyAsync("ghost", "kid-1"));
        Assert.Null(await provider.GetPublicKeyAsync("ghost", "kid-1"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FetchFailuresAndMalformedJwksFailClosed()
    {
        var provider = Provider(_ => Task.FromException<string?>(new HttpRequestException("down")));
        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-1"));

        var malformed = Provider(_ => Task.FromResult<string?>("not-json"));
        Assert.Null(await malformed.GetPublicKeyAsync("c", "kid-1"));

        var nonRsa = Provider(_ => Task.FromResult<string?>(
            """{"keys":[{"kty":"EC","kid":"e1","crv":"P-256","x":"a","y":"b"}]}"""));
        Assert.Null(await nonRsa.GetPublicKeyAsync("c", "e1"));
    }

    [Fact]
    public async Task PositiveResultIsCachedWithinDuration()
    {
        var calls = 0;
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ =>
        {
            calls++;
            return Task.FromResult<string?>(Jwks(signer));
        });

        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-1"));
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-1"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CacheIsBoundedByMaxCacheEntries()
    {
        var provider = new JwksClientAssertionKeyProvider(new JwksClientAssertionKeyOptions
        {
            FetchJwks = (_, _) => Task.FromResult<string?>(null),
            MaxCacheEntries = 4
        });

        foreach (var index in Enumerable.Range(0, 9))
            Assert.Null(await provider.GetPublicKeyAsync($"client-{index}", "kid-1"));

        var entries = (System.Collections.ICollection)typeof(JwksClientAssertionKeyProvider)
            .GetField("_entries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(provider)!;
        Assert.True(entries.Count <= 4, $"expected a bounded cache, got {entries.Count} entries");
    }

    [Fact]
    public async Task ReturnedParametersStayUsableAcrossCacheRefresh()
    {
        using var first = JwtSigning.CreateRsaKey("kid-1");
        using var second = JwtSigning.CreateRsaKey("kid-2");
        var version = 0;
        var provider = new JwksClientAssertionKeyProvider(new JwksClientAssertionKeyOptions
        {
            FetchJwks = (_, _) => Task.FromResult<string?>(version == 0 ? Jwks(first) : Jwks(second)),
            CacheDuration = TimeSpan.FromMilliseconds(60),
            MissCacheDuration = TimeSpan.FromMilliseconds(60)
        });

        var key = await provider.GetPublicKeyAsync("c", "kid-1");
        Assert.NotNull(key);

        version = 1;
        await Task.Delay(120); // past CacheDuration: next lookup refreshes the set
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-2"));

        // The parameters handed out before the refresh must still verify - immutable value data.
        using var material = MaterialOf(key);
        var assertion = ClientAssertion.Sign(first, "c", "aud");
        var claims = JwtSigning.ValidateAccessToken(assertion, "c", "aud", material);
        Assert.Equal("c", claims["sub"]);
    }

    [Fact]
    public async Task ReturnedParametersAreAPrivateCopy()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(signer)));

        var first = await provider.GetPublicKeyAsync("c", "kid-1");
        Assert.NotNull(first);
        first.Parameters.Modulus![0] ^= 0xFF; // callers get private arrays - mutation stays local

        var second = await provider.GetPublicKeyAsync("c", "kid-1");
        Assert.NotNull(second);
        using var material = MaterialOf(second);
        var claims = JwtSigning.ValidateAccessToken(
            ClientAssertion.Sign(signer, "c", "aud"), "c", "aud", material);
        Assert.Equal("c", claims["sub"]);
    }

    [Fact]
    public void RegistrationWiresProviderAndValidates()
    {
        var services = new ServiceCollection();
        services.AddPubSoftJwksClientAssertionKeyProvider(o => o.FetchJwks = (_, _) => Task.FromResult<string?>(null));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<JwksClientAssertionKeyProvider>(provider.GetRequiredService<IClientAssertionKeyProvider>());

        Assert.Throws<ArgumentNullException>(() => new ServiceCollection()
            .AddPubSoftJwksClientAssertionKeyProvider(_ => { }));
    }

    [Fact]
    public async Task CallerCancellationDoesNotPoisonNegativeCache()
    {
        // Regression for the audit finding: one caller's aborted fetch must not become a
        // negative-cache miss for later callers - the endpoint may be perfectly healthy.
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var fetches = 0;
        var provider = new JwksClientAssertionKeyProvider(new JwksClientAssertionKeyOptions
        {
            FetchJwks = async (_, ct) =>
            {
                fetches++;
                if (fetches == 1)
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return (string?)Jwks(signer);
            },
        });

        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetPublicKeyAsync("svc-caller", "kid-1", cts.Token).AsTask());

        var key = await provider.GetPublicKeyAsync("svc-caller", "kid-1");
        Assert.NotNull(key);
        Assert.Equal(2, fetches);
    }

    private static JwksClientAssertionKeyProvider Provider(Func<string, Task<string?>> fetch)
        => new(new JwksClientAssertionKeyOptions { FetchJwks = (clientId, _) => fetch(clientId) });

    private static RsaSigningKeyMaterial MaterialOf(ClientAssertionPublicKey key)
    {
        var rsa = RSA.Create();
        rsa.ImportParameters(key.Parameters);
        return JwtSigning.ImportRsaPublicKey(key.KeyId, rsa);
    }

    private static string Jwks(params RsaSigningKeyMaterial[] materials)
    {
        var keys = string.Join(",", materials.Select(m =>
        {
            var p = m.Rsa.ExportParameters(false);
            return $$"""{"kty":"RSA","kid":"{{m.KeyId}}","use":"sig","alg":"RS256","n":"{{B64(p.Modulus!)}}","e":"{{B64(p.Exponent!)}}"}""";
        }));
        return $$"""{"keys":[{{keys}}]}""";
    }

    private static string B64(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
