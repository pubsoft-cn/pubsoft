using PubSoft.Authentication.OAuthProviders;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AlipayOAuthWaveTests
{
    private sealed class Cfg(OAuthChannelConfig? c) : IOAuthChannelConfigProvider
    {
        public Task<OAuthChannelConfig?> GetByAppIdAsync(string a, CancellationToken ct = default) => Task.FromResult(c);
        public Task<OAuthChannelConfig?> GetDefaultAsync(string p, string ch, CancellationToken ct = default) => Task.FromResult(c);
        public Task<List<OAuthChannelConfig>> ListByProviderAsync(string p, CancellationToken ct = default) => Task.FromResult(c is null ? new() : new List<OAuthChannelConfig> { c });
        public Task<List<OAuthChannelConfig>> ListAsync(CancellationToken ct = default) => Task.FromResult(c is null ? new() : new List<OAuthChannelConfig> { c });
    }

    private static AlipayOAuthProvider P(OAuthChannelConfig? c) =>
        new(new Cfg(c), new HttpClient(new HttpClientHandler()));

    [Fact]
    public void SupportsMiniProgramAndWeb()
    {
        var p = P(null);
        Assert.True(p.SupportsChannelType("MiniProgram"));
        Assert.True(p.SupportsChannelType("Web"));
        Assert.False(p.SupportsChannelType("OpenPlatform"));
    }

    [Fact]
    public async Task AuthorizeUrlEncodesParams()
    {
        var r = await P(null).GetAuthorizeUrlAsync(new OAuthAuthorizeUrlRequest
        { AppId = "a&b", RedirectUri = "https://cb/?x=1", State = "s 1" }, TestContext.Current.CancellationToken);
        Assert.True(r.Success);
        Assert.Contains("app_id=a%26b", r.AuthorizeUrl);
        Assert.Contains("redirect_uri=https%3a%2f%2fcb%2f%3fx%3d1", r.AuthorizeUrl.ToLowerInvariant());
        Assert.Contains("state=s%201", r.AuthorizeUrl);
        Assert.Contains("scope=auth_user", r.AuthorizeUrl);
    }

    [Fact]
    public async Task ResolveConfigThrowsOnEmptyAppId()
        => await Assert.ThrowsAsync<InvalidOperationException>(() =>
            P(null).ExchangeCodeAsync("  ", "code", ct: TestContext.Current.CancellationToken));

    [Fact]
    public async Task ResolveConfigThrowsOnMissingConfig()
        => await Assert.ThrowsAsync<InvalidOperationException>(() =>
            P(null).ExchangeCodeAsync("no-cfg", "code", ct: TestContext.Current.CancellationToken));

    private sealed class Http2(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }

    private static (string privateKeyPem, string publicKeyBase64) GenerateRsa2Pair()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        return (pem, System.Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()));
    }

    private static AlipayOAuthProvider P2(HttpMessageHandler http, string? platformKey)
    {
        var (privateKeyPem, generatedPublic) = GenerateRsa2Pair();
        var extra = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?>
        { ["PrivateKeyPem"] = privateKeyPem, ["PlatformPublicKeyPem"] = platformKey });
        return new AlipayOAuthProvider(
            new Cfg(new OAuthChannelConfig { AppId = "a1", ExtraJson = extra }),
            new HttpClient(http));
    }

    [Fact]
    public async Task ExchangeFailsClosedWhenPlatformKeyMissing()
    {
        // Regression: verification used to be skipped silently when the platform key was
        // absent - an unverified payment flow by configuration omission. Must fail closed.
        var body = """{"alipay_system_oauth_token_response":{"code":"10000","msg":"Success","access_token":"at"},"sign":"x"}""";
        var r = await P2(new Http2(body), platformKey: null)
            .ExchangeCodeAsync("a1", "code", ct: TestContext.Current.CancellationToken);
        Assert.False(r.Success);
        Assert.Contains("platform public key", r.Message ?? "");
    }

    [Fact]
    public async Task ExchangeFailsClosedWhenSignMissing()
    {
        // Regression: a response with the sign field stripped used to pass unverified.
        // Signed responses are mandatory - absence is tampering evidence, not a skip case.
        var (_, publicKey) = GenerateRsa2Pair();
        var body = """{"alipay_system_oauth_token_response":{"code":"10000","msg":"Success","access_token":"at"}}""";
        var r = await P2(new Http2(body), publicKey)
            .ExchangeCodeAsync("a1", "code", ct: TestContext.Current.CancellationToken);
        Assert.False(r.Success);
        Assert.Contains("carries no signature", r.Message ?? "");
    }
}

