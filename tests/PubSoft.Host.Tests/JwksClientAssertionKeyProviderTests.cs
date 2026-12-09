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

        var key = await provider.GetPublicKeyAsync("svc-caller", "kid-1", TestContext.Current.CancellationToken);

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

        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-missing", TestContext.Current.CancellationToken));
        // kid-less assertion against a multi-key set is ambiguous - fail closed.
        Assert.Null(await provider.GetPublicKeyAsync("c", null, TestContext.Current.CancellationToken));
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-2", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task KidLessAssertionResolvesSingleKeySet()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(signer)));

        Assert.NotNull(await provider.GetPublicKeyAsync("c", null, TestContext.Current.CancellationToken));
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

        Assert.Null(await provider.GetPublicKeyAsync("ghost", "kid-1", TestContext.Current.CancellationToken));
        Assert.Null(await provider.GetPublicKeyAsync("ghost", "kid-1", TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FetchFailuresAndMalformedJwksFailClosed()
    {
        var provider = Provider(_ => Task.FromException<string?>(new HttpRequestException("down")));
        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));

        var malformed = Provider(_ => Task.FromResult<string?>("not-json"));
        Assert.Null(await malformed.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));

        var nonRsa = Provider(_ => Task.FromResult<string?>(
            """{"keys":[{"kty":"EC","kid":"e1","crv":"P-256","x":"a","y":"b"}]}"""));
        Assert.Null(await nonRsa.GetPublicKeyAsync("c", "e1", TestContext.Current.CancellationToken));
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

        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));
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
            Assert.Null(await provider.GetPublicKeyAsync($"client-{index}", "kid-1", TestContext.Current.CancellationToken));

        var entries = (System.Collections.ICollection)typeof(JwksClientAssertionKeyProvider)
            .GetField("_entries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(provider)!;
        Assert.True(entries.Count <= 4, $"expected a bounded cache, got {entries.Count} entries");
    }

    [Fact]
    public async Task ReturnedKeysStayUsableAcrossCacheRefresh()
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

        var key = await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken);
        Assert.NotNull(key);

        version = 1;
        await Task.Delay(120, TestContext.Current.CancellationToken); // past CacheDuration: next lookup refreshes the set
        Assert.NotNull(await provider.GetPublicKeyAsync("c", "kid-2", TestContext.Current.CancellationToken));

        // The parameters handed out before the refresh must still verify - immutable value data.
        using var material = MaterialOf(key);
        var assertion = ClientAssertion.Sign(first, "c", "aud");
        var claims = JwtSigning.ValidateAccessToken(assertion, "c", "aud", material);
        Assert.Equal("c", claims["sub"]);
    }

    [Fact]
    public async Task ReturnedJwkCopiesAreIndependent()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var provider = Provider(_ => Task.FromResult<string?>(Jwks(signer)));

        var first = await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        var mutableCopy = first.CreateJsonWebKey();
        mutableCopy.N = (mutableCopy.N![0] == 'A' ? 'B' : 'A') + mutableCopy.N[1..]; // callers receive mutable copies - the cached snapshot stays intact
        Assert.NotEqual(mutableCopy.N, first.CreateJsonWebKey().N);

        var second = await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken);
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

        var key = await provider.GetPublicKeyAsync("svc-caller", "kid-1", TestContext.Current.CancellationToken);
        Assert.NotNull(key);
        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task JwksDocumentExceedingKeyCapFailsClosedBeforeRsaValidation()
    {
        // Audit finding: MaxCacheEntries bounds client-id entries, but a single JWKS
        // document could claim unlimited keys - each parsed with RSA validation CPU
        // and all held under one cache entry. Documents over the cap are rejected before
        // importing or validating RSA material.
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        var p = signer.Rsa.ExportParameters(false);
        var keys = string.Join(",", Enumerable.Range(0, 5).Select(i =>
            $$"""{"kty":"RSA","kid":"kid-{{i}}","use":"sig","alg":"RS256","n":"{{B64(p.Modulus!)}}","e":"{{B64(p.Exponent!)}}"}"""));
        var oversized = $$"""{"keys":[{{keys}}]}""";

        var provider = new JwksClientAssertionKeyProvider(new JwksClientAssertionKeyOptions
        {
            FetchJwks = (_, _) => Task.FromResult<string?>(oversized),
            MaxKeysPerDocument = 4,
        });

        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection()
            .AddPubSoftJwksClientAssertionKeyProvider(o =>
            {
                o.FetchJwks = (_, _) => Task.FromResult<string?>(null);
                o.MaxKeysPerDocument = 0;
            }));
    }

    [Fact]
    public async Task JwksDocumentExceedingByteCapFailsClosedBeforeParsing()
    {
        using var signer = JwtSigning.CreateRsaKey("kid-1");
        const int maxBytes = 1024;
        var jwks = Jwks(signer);
        Assert.True(jwks.Length < maxBytes);
        var oversized = jwks + new string(' ', maxBytes - jwks.Length + 1);
        var provider = new JwksClientAssertionKeyProvider(new JwksClientAssertionKeyOptions
        {
            FetchJwks = (_, _) => Task.FromResult<string?>(oversized),
            MaxDocumentBytes = maxBytes,
        });

        Assert.Null(await provider.GetPublicKeyAsync("c", "kid-1", TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection()
            .AddPubSoftJwksClientAssertionKeyProvider(o =>
            {
                o.FetchJwks = (_, _) => Task.FromResult<string?>(null);
                o.MaxDocumentBytes = 0;
            }));
    }
    private static JwksClientAssertionKeyProvider Provider(Func<string, Task<string?>> fetch)
        => new(new JwksClientAssertionKeyOptions { FetchJwks = (clientId, _) => fetch(clientId) });

    private static IJwtPublicSigningKeyMaterial MaterialOf(ClientAssertionPublicKey key)
        => JwtSigning.ImportPublicJwk(key.CreateJsonWebKey());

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
