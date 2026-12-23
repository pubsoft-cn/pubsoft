using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using PubSoft.AspNetCore.Authentication;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class RemoteClientCredentialVerifierTests
{
    [Fact]
    public async Task SuccessMapsClientIdTenantAndClaims()
    {
        HttpRequestMessage? captured = null;
        var verifier = Verifier(request =>
        {
            captured = request;
            return Json(HttpStatusCode.OK,
                new { success = true, clientId = "svc-billing", tenantId = 42, claims = new { scope = "read" } });
        });

        var result = await verifier.VerifyAsync("svc-billing", "secret-1", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("svc-billing", result.ClientId);
        Assert.Equal(42L, result.TenantId);
        Assert.Equal("read", result.Claims?["scope"]);

        Assert.NotNull(captured);
        var body = await captured!.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("svc-billing", document.RootElement.GetProperty("clientId").GetString());
        Assert.Equal("secret-1", document.RootElement.GetProperty("clientSecret").GetString());
        Assert.Equal("https://registry.example/validate-secret", captured.RequestUri!.ToString());
    }

    [Fact]
    public async Task ConfigureRequestIsAppliedBeforeSend()
    {
        HttpRequestMessage? captured = null;
        var options = DefaultOptions();
        options.ConfigureRequest = request =>
        {
            request.Headers.TryAddWithoutValidation("X-Client-Id", "svc-caller");
            request.Headers.TryAddWithoutValidation("X-Client-Secret", "caller-secret");
        };
        var verifier = Verifier(request =>
        {
            captured = request;
            return Json(HttpStatusCode.OK, new { success = true, clientId = "svc-billing" });
        }, options);

        var result = await verifier.VerifyAsync("svc-billing", "secret-1", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("svc-caller", captured!.Headers.GetValues("X-Client-Id").Single());
        Assert.Equal("caller-secret", captured.Headers.GetValues("X-Client-Secret").Single());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task NonSuccessStatusFailsClosed(HttpStatusCode status)
    {
        var verifier = Verifier(_ => new HttpResponseMessage(status));
        var result = await verifier.VerifyAsync("c", "s", TestContext.Current.CancellationToken);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task MalformedOrDeclinedPayloadsFailClosed()
    {
        var declined = Verifier(_ => Json(HttpStatusCode.OK, new { success = false }));
        Assert.False((await declined.VerifyAsync("c", "s", TestContext.Current.CancellationToken)).Success);

        var missingClientId = Verifier(_ => Json(HttpStatusCode.OK, new { success = true }));
        Assert.False((await missingClientId.VerifyAsync("c", "s", TestContext.Current.CancellationToken)).Success);

        var garbage = Verifier(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not json", Encoding.UTF8, "application/json")
        });
        Assert.False((await garbage.VerifyAsync("c", "s", TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task TransportErrorsFailClosed()
    {
        var verifier = Verifier(_ => throw new HttpRequestException("connection refused"));
        Assert.False((await verifier.VerifyAsync("c", "s", TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task EnabledCacheDeduplicatesBothOutcomes()
    {
        var calls = 0;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var options = DefaultOptions();
        options.CacheMinutes = 5;

        var failing = Verifier(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.Unauthorized); }, options, cache);
        await failing.VerifyAsync("c", "bad", TestContext.Current.CancellationToken);
        await failing.VerifyAsync("c", "bad", TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);

        var succeeding = Verifier(_ => { calls++; return Json(HttpStatusCode.OK, new { success = true, clientId = "c" }); }, options, cache);
        await succeeding.VerifyAsync("c", "good", TestContext.Current.CancellationToken);
        await succeeding.VerifyAsync("c", "good", TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RemoteCredentialFailureCacheIsShortLived()
    {
        var calls = 0;
        using var cache = new CacheEntryProbe();
        var options = DefaultOptions();
        options.CacheMinutes = 5;

        var failing = Verifier(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.Unauthorized); }, options, cache);
        await failing.VerifyAsync("c", "bad", TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromMinutes(1), cache.LastRelativeTtl);

        var succeeding = Verifier(_ => { calls++; return Json(HttpStatusCode.OK, new { success = true, clientId = "c" }); }, options, cache);
        await succeeding.VerifyAsync("c", "good", TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromMinutes(5), cache.LastRelativeTtl);
    }

    [Fact]
    public async Task NegativeCacheCanBeDisabledIndependently()
    {
        var calls = 0;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var options = DefaultOptions();
        options.CacheMinutes = 5;
        options.NegativeCacheSeconds = 0;

        var verifier = Verifier(_ =>
        {
            calls++;
            return calls <= 2
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(HttpStatusCode.OK, new { success = true, clientId = "c" });
        }, options, cache);

        await verifier.VerifyAsync("c", "bad", TestContext.Current.CancellationToken);
        await verifier.VerifyAsync("c", "bad", TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);

        await verifier.VerifyAsync("c", "good", TestContext.Current.CancellationToken);
        await verifier.VerifyAsync("c", "good", TestContext.Current.CancellationToken);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void OptionsValidateFailClosed()
    {
        Assert.Throws<ArgumentNullException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions()));

        Assert.Throws<ArgumentException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("http://registry.example/v") }));

        // Loopback plaintext is allowed for development.
        _ = Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("http://localhost:8080/v") });

        Assert.Throws<ArgumentOutOfRangeException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("https://r.example/v"), Timeout = TimeSpan.FromSeconds(16) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("https://r.example/v"), CacheMinutes = 61 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("https://r.example/v"), NegativeCacheSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Verifier(_ => throw new NotImplementedException(),
            new RemoteClientCredentialOptions { Endpoint = new Uri("https://r.example/v"), NegativeCacheSeconds = 3601 }));
    }

    [Fact]
    public void RegistrationWiresVerifierAndValidatesAtRegistration()
    {
        var services = new ServiceCollection();
        services.AddPubSoftRemoteClientCredentialVerifier(options =>
            options.Endpoint = new Uri("https://registry.example/validate-secret"));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<RemoteClientCredentialVerifier>(provider.GetRequiredService<IClientCredentialVerifier>());

        Assert.Throws<ArgumentNullException>(() => new ServiceCollection()
            .AddPubSoftRemoteClientCredentialVerifier(_ => { }));
    }

    private static RemoteClientCredentialVerifier Verifier(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        RemoteClientCredentialOptions? options = null,
        IMemoryCache? cache = null)
        => new(new HttpClient(new StubHandler(respond)), options ?? DefaultOptions(), cache);

    private static RemoteClientCredentialOptions DefaultOptions() => new()
    {
        Endpoint = new Uri("https://registry.example/validate-secret")
    };

    private static HttpResponseMessage Json(HttpStatusCode status, object payload)
        => new(status) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };

    private sealed class CacheEntryProbe : IMemoryCache
    {
        private readonly MemoryCache _inner = new(new MemoryCacheOptions());

        public TimeSpan? LastRelativeTtl { get; private set; }

        public ICacheEntry CreateEntry(object key) => new Entry(_inner.CreateEntry(key), this);
        public void Remove(object key) => _inner.Remove(key);
        public bool TryGetValue(object key, out object? value) => _inner.TryGetValue(key, out value);
        public void Dispose() => _inner.Dispose();

        private sealed class Entry(ICacheEntry inner, CacheEntryProbe owner) : ICacheEntry
        {
            public object Key => inner.Key;
            public object? Value { get => inner.Value; set => inner.Value = value; }
            public DateTimeOffset? AbsoluteExpiration { get => inner.AbsoluteExpiration; set => inner.AbsoluteExpiration = value; }
            public TimeSpan? AbsoluteExpirationRelativeToNow
            {
                get => inner.AbsoluteExpirationRelativeToNow;
                set
                {
                    inner.AbsoluteExpirationRelativeToNow = value;
                    owner.LastRelativeTtl = value;
                }
            }
            public TimeSpan? SlidingExpiration { get => inner.SlidingExpiration; set => inner.SlidingExpiration = value; }
            public IList<IChangeToken> ExpirationTokens => inner.ExpirationTokens;
            public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks => inner.PostEvictionCallbacks;
            public CacheItemPriority Priority { get => inner.Priority; set => inner.Priority = value; }
            public long? Size { get => inner.Size; set => inner.Size = value; }
            public void Dispose() => inner.Dispose();
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
