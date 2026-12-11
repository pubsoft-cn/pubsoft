using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using PubSoft.Authentication.Jwt.AspNetCore;
using PubSoft.Monitoring;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class DualJwtWaveTests
{
    private const string Issuer = "https://id.test";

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

    private static ServiceProvider BuildProvider(Dictionary<string, string?> values)
    {
        var effectiveValues = new Dictionary<string, string?>(values, StringComparer.Ordinal);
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
}
