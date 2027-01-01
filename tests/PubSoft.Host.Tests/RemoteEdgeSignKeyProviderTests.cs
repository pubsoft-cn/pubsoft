using Microsoft.Extensions.DependencyInjection;
using PubSoft.Edge;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class RemoteEdgeSignKeyProviderTests
{
    [Fact]
    public void RegistryKeysAreServed()
    {
        var provider = Provider(ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
            [new("app-1", "key-1"), new("dev-2", "key-2", "md5")]));
        WaitLoaded(provider);

        Assert.Equal("key-1", provider.GetSecretKey("app-1"));
        Assert.Equal("key-2", provider.GetSecretKey("dev-2"));
        Assert.Equal(EdgeAuthScheme.Md5, provider.GetAllowedScheme("dev-2"));
        Assert.Null(provider.GetAllowedScheme("app-1"));
    }

    [Fact]
    public void LocalKeysServeAsFallbackAndRegistryWins()
    {
        var provider = Provider(ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
                [new("app-1", "remote-key")]),
            localKeys: new Dictionary<string, string> { ["app-1"] = "local-key", ["dev-x"] = "local-only" });
        WaitLoaded(provider);

        Assert.Equal("remote-key", provider.GetSecretKey("app-1"));
        Assert.Equal("local-only", provider.GetSecretKey("dev-x"));
    }

    [Fact]
    public void NullFetchKeepsLastGoodPool()
    {
        var calls = 0;
        var provider = Provider(ct =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
                calls == 1 ? [new("app-1", "key-1")] : null);
        }, refreshInterval: TimeSpan.FromMilliseconds(50));
        WaitLoaded(provider);
        Assert.Equal("key-1", provider.GetSecretKey("app-1"));

        // Wait for a timer-driven refresh returning null - the pool must survive it. Poll the
        // processed failure rather than the fetch count: the count increments when the fetch
        // starts, racing the continuation that records the failure, and a loaded CI runner can
        // starve the 50ms timer well past a 1s budget.
        for (var i = 0; i < 250 && provider.LastFetchError is null; i++)
            Thread.Sleep(20);
        Assert.True(calls >= 2);
        Assert.Equal("fetch returned no entries", provider.LastFetchError);
        Assert.Equal("key-1", provider.GetSecretKey("app-1"));
    }

    [Fact]
    public void FailedFetchKeepsLocalKeys()
    {
        var provider = Provider(ct => Task.FromException<IReadOnlyList<EdgeSignKeyEntry>?>(
                new HttpRequestException("registry down")),
            localKeys: new Dictionary<string, string> { ["app-1"] = "local-key" });
        Thread.Sleep(50);
        Assert.Equal("local-key", provider.GetSecretKey("app-1"));
    }

    [Fact]
    public void UnknownClientReturnsNullFailClosed()
    {
        var provider = Provider(ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
            [new("app-1", "key-1")]));
        WaitLoaded(provider);
        Assert.Null(provider.GetSecretKey("ghost"));
    }

    [Fact]
    public void SchemeAliasesMap()
    {
        var provider = Provider(ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
        [
            new("a", "k", "HMAC"), new("b", "k", "session"), new("c", "k", "SessionKey"),
            new("d", "k", "none"),
        ]));
        WaitLoaded(provider);

        Assert.Equal(EdgeAuthScheme.Hmac, provider.GetAllowedScheme("a"));
        Assert.Equal(EdgeAuthScheme.Session, provider.GetAllowedScheme("b"));
        Assert.Equal(EdgeAuthScheme.Session, provider.GetAllowedScheme("c"));
        Assert.Equal(EdgeAuthScheme.None, provider.GetAllowedScheme("d"));
    }

    [Fact]
    public void UnknownLegacySchemePinInvalidatesBundleWithoutDroppingLastGoodPool()
    {
        var calls = 0;
        var provider = Provider(ct =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
                calls == 1 ? [new("app-1", "key-1")] : [new("app-1", "key-1", "bogus")]);
        }, refreshInterval: TimeSpan.FromMilliseconds(50));
        WaitLoaded(provider);
        Assert.Equal("key-1", provider.GetSecretKey("app-1"));

        for (var i = 0; i < 250 && provider.LastFetchError is null; i++)
            Thread.Sleep(20);

        Assert.NotNull(provider.LastFetchError);
        Assert.Contains("not a known edge auth scheme", provider.LastFetchError, StringComparison.Ordinal);
        Assert.Equal("key-1", provider.GetSecretKey("app-1"));
        provider.Dispose();
    }


    [Fact]
    public void ClientPoliciesAreServedWithIndependentSecretAndSchemeAxes()
    {
        var provider = PolicyProvider(ct => Task.FromResult<IReadOnlyList<EdgeClientPolicy>?>(
        [
            new("public-client", [EdgeAuthScheme.None, EdgeAuthScheme.Session]),
            new("trusted-client", [EdgeAuthScheme.Hmac], "trusted-key"),
            new("disabled-client", [EdgeAuthScheme.None], enabled: false),
        ]));
        WaitLoaded(provider);

        var publicPolicy = provider.GetClientPolicy("public-client");
        Assert.NotNull(publicPolicy);
        Assert.Null(provider.GetSecretKey("public-client"));
        Assert.Equal([EdgeAuthScheme.None, EdgeAuthScheme.Session], publicPolicy!.AllowedSchemes.ToArray());

        var trustedPolicy = provider.GetClientPolicy("trusted-client");
        Assert.NotNull(trustedPolicy);
        Assert.Equal("trusted-key", provider.GetSecretKey("trusted-client"));
        Assert.Equal([EdgeAuthScheme.Hmac], trustedPolicy!.AllowedSchemes.ToArray());
        Assert.Equal(EdgeAuthScheme.Hmac, provider.GetAllowedScheme("trusted-client"));
        Assert.Null(provider.GetAllowedScheme("public-client")); // multi-scheme policies cannot project to the legacy single pin
        Assert.False(provider.GetClientPolicy("disabled-client")!.Enabled);
        provider.Dispose();
    }

    [Fact]
    public void ClientPolicyModeRejectsInvalidBundlesWithoutDroppingLastGoodPool()
    {
        var calls = 0;
        var provider = PolicyProvider(ct =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<IReadOnlyList<EdgeClientPolicy>?>(
                calls == 1
                    ? [new("trusted-client", [EdgeAuthScheme.Hmac], "trusted-key")]
                    : [new("broken-client", [EdgeAuthScheme.Hmac], null)]);
        }, refreshInterval: TimeSpan.FromMilliseconds(50));
        WaitLoaded(provider);
        Assert.Equal("trusted-key", provider.GetSecretKey("trusted-client"));

        for (var i = 0; i < 250 && provider.LastFetchError is null; i++)
            Thread.Sleep(20);

        Assert.NotNull(provider.LastFetchError);
        Assert.Contains("requires non-empty secret material", provider.LastFetchError, StringComparison.Ordinal);
        Assert.Equal("trusted-key", provider.GetSecretKey("trusted-client"));
        provider.Dispose();
    }

    [Fact]
    public void ClientPolicyConstructorRejectsInvalidSecretAndSchemeShapes()
    {
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy("secret-without-signature", [EdgeAuthScheme.None], "secret"));
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy("empty-schemes", [], null));
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy("unknown-scheme", [(EdgeAuthScheme)99], null));
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy("signing-without-secret", [EdgeAuthScheme.Hmac], null));
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy("whitespace-secret", [EdgeAuthScheme.Hmac], "   "));
        Assert.Throws<ArgumentException>(() => new EdgeClientPolicy(" padded-client", [EdgeAuthScheme.None], null));
        AssertInvalidPolicyRejected(null);
    }

    [Fact]
    public void ClientPolicyModeTreatsLocalKeysAsTrustedHmacFallback()
    {
        var provider = PolicyProvider(ct => Task.FromResult<IReadOnlyList<EdgeClientPolicy>?>([]),
            localKeys: new Dictionary<string, string> { ["ops-client"] = "local-key" });
        WaitLoaded(provider);

        var policy = provider.GetClientPolicy("ops-client");
        Assert.NotNull(policy);
        Assert.Equal([EdgeAuthScheme.Hmac], policy!.AllowedSchemes.ToArray());
        Assert.Equal("local-key", provider.GetSecretKey("ops-client"));
        provider.Dispose();
    }



    [Fact]
    public void ClientPolicyEqualityTreatsAllowedSchemesAsASet()
    {
        var left = new EdgeClientPolicy("public-client", [EdgeAuthScheme.None, EdgeAuthScheme.Session]);
        var right = new EdgeClientPolicy("public-client", [EdgeAuthScheme.Session, EdgeAuthScheme.None, EdgeAuthScheme.Session]);

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void ClientPolicyDiagnosticRepresentationRedactsSigningMaterial()
    {
        var rendered = new EdgeClientPolicy("trusted", [EdgeAuthScheme.Hmac], "super-secret").ToString();

        Assert.DoesNotContain("super-secret", rendered, StringComparison.Ordinal);
        Assert.Contains("<redacted>", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void MissBeforeFirstFetchTriggersSyncPull()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<EdgeSignKeyEntry>?>();
        var provider = Provider(ct => gate.Task);
        gate.TrySetResult([new("late", "key-late")]);
        Assert.Equal("key-late", provider.GetSecretKey("late"));
    }

    [Fact]
    public void RegistrationWiresBothInterfacesAndValidates()
    {
        var services = new ServiceCollection();
        services.AddRemoteEdgeSignKeys(o => o.FetchKeys = ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>([]));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<RemoteEdgeSignKeyProvider>(provider.GetRequiredService<IEdgeSignKeyProvider>());
        Assert.IsType<RemoteEdgeSignKeyProvider>(provider.GetRequiredService<IEdgeSchemePolicy>());
        Assert.IsType<RemoteEdgeSignKeyProvider>(provider.GetRequiredService<IEdgeClientPolicyProvider>());
        Assert.IsType<RemoteEdgeSignKeyProvider>(provider.GetRequiredService<IEdgeSignKeyPoolStatus>());

        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddRemoteEdgeSignKeys(_ => { }));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddRemoteEdgeSignKeys(o =>
        {
            o.FetchKeys = ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>([]);
            o.FetchClientPolicies = ct => Task.FromResult<IReadOnlyList<EdgeClientPolicy>?>([]);
        }));
    }

    [Fact]
    public void PoolStatusReportsLocalFallbackBeforeFirstFetchOutcome()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<EdgeSignKeyEntry>?>();
        var provider = Provider(ct => gate.Task,
            localKeys: new Dictionary<string, string> { ["app-1"] = "local-key" });

        // While the first fetch is still in flight the pool is in the neutral startup state.
        Assert.Equal(EdgeSignKeyPoolSource.LocalFallback, provider.Source);
        gate.TrySetResult([new("app-1", "remote-key")]);
        WaitLoaded(provider);
        provider.Dispose();
    }

    [Fact]
    public void PoolStatusReportsDegradedWhenInitialFetchFails()
    {
        // An initial registry outage must be visible to readiness checks - key rotations are
        // not propagating even though the local fallback keys keep serving traffic.
        var provider = Provider(ct => Task.FromException<IReadOnlyList<EdgeSignKeyEntry>?>(
                new HttpRequestException("registry down")),
            localKeys: new Dictionary<string, string> { ["app-1"] = "local-key" });
        for (var i = 0; i < 50 && provider.LastFetchError is null; i++)
            Thread.Sleep(10);

        Assert.Equal(EdgeSignKeyPoolSource.Degraded, provider.Source);
        Assert.Null(provider.LastFetchSucceededUtc);
        Assert.Equal("registry down", provider.LastFetchError);
        provider.Dispose();
    }

    [Fact]
    public void HungFetchTimesOutAndFailsClosedWithinBudget()
    {
        // A registry delegate that never completes must not block the synchronous first-miss
        // lookup beyond RefreshOnMissTimeout - before the fix the budget only covered the lock
        // wait and the fetch itself could hang the request thread indefinitely.
        var never = new TaskCompletionSource<IReadOnlyList<EdgeSignKeyEntry>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new RemoteEdgeSignKeyProvider(new RemoteEdgeSignKeyOptions
        {
            FetchKeys = ct => never.Task,
            RefreshInterval = TimeSpan.FromMinutes(10),
            RefreshOnMissTimeout = TimeSpan.FromMilliseconds(200),
        });

        var started = Environment.TickCount64;
        var key = provider.GetSecretKey("app-1");
        var elapsedMs = Environment.TickCount64 - started;

        Assert.Null(key);
        Assert.True(elapsedMs < 5_000, $"first-miss lookup blocked {elapsedMs}ms - budget not enforced");
        for (var i = 0; i < 100 && provider.LastFetchError is null; i++)
            Thread.Sleep(20);
        Assert.Contains("did not complete", provider.LastFetchError, StringComparison.Ordinal);
        Assert.Equal(EdgeSignKeyPoolSource.Degraded, provider.Source);
        provider.Dispose();
    }

    [Fact]
    public void ZombieFetchReleasesLockAfterCompletionSoRotationResumes()
    {
        // The overrunning fetch keeps the lock until it finishes (no unbounded overlapping
        // fetches); once it completes, later refreshes must be able to apply new keys.
        var gate = new TaskCompletionSource<IReadOnlyList<EdgeSignKeyEntry>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new RemoteEdgeSignKeyProvider(new RemoteEdgeSignKeyOptions
        {
            FetchKeys = ct =>
            {
                var call = Interlocked.Increment(ref calls);
                return call == 1
                    ? gate.Task
                    : Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>([new("app-1", "rotated-key")]);
            },
            RefreshInterval = TimeSpan.FromMilliseconds(100),
            RefreshOnMissTimeout = TimeSpan.FromMilliseconds(150),
        });

        // Wait for the first fetch to time out, then let the zombie complete.
        for (var i = 0; i < 100 && provider.LastFetchError is null; i++)
            Thread.Sleep(20);
        Assert.Contains("did not complete", provider.LastFetchError, StringComparison.Ordinal);
        gate.TrySetResult([new("app-1", "stale-key")]);

        // Once the zombie finishes, the lock frees and a subsequent timer refresh applies the
        // fresh bundle - the late zombie result itself must be discarded.
        for (var i = 0; i < 250 && provider.GetSecretKey("app-1") != "rotated-key"; i++)
            Thread.Sleep(20);
        Assert.Equal("rotated-key", provider.GetSecretKey("app-1"));
        provider.Dispose();
    }

    [Fact]
    public void PoolStatusReportsRemoteAfterSuccessfulFetch()
    {
        var provider = Provider(ct => Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
            [new("app-1", "key-1")]));
        WaitLoaded(provider);

        Assert.Equal(EdgeSignKeyPoolSource.Remote, provider.Source);
        Assert.NotNull(provider.LastFetchSucceededUtc);
        Assert.Null(provider.LastFetchError);
        provider.Dispose();
    }

    [Fact]
    public void PoolStatusReportsDegradedWhenLoadedPoolStales()
    {
        var calls = 0;
        var provider = Provider(ct =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<IReadOnlyList<EdgeSignKeyEntry>?>(
                calls == 1 ? [new("app-1", "key-1")] : null);
        }, refreshInterval: TimeSpan.FromMilliseconds(50));
        WaitLoaded(provider);
        // Poll the status itself: the fetch count increments before the continuation records
        // the failure, so waiting on it lets the assertion slip through unprocessed.
        for (var i = 0; i < 250 && provider.Source != EdgeSignKeyPoolSource.Degraded; i++)
            Thread.Sleep(20);

        Assert.Equal(EdgeSignKeyPoolSource.Degraded, provider.Source);
        Assert.NotNull(provider.LastFetchSucceededUtc);
        Assert.Equal("fetch returned no entries", provider.LastFetchError);
        Assert.Equal("key-1", provider.GetSecretKey("app-1"));
        provider.Dispose();
    }

    private static RemoteEdgeSignKeyProvider Provider(
        Func<CancellationToken, Task<IReadOnlyList<EdgeSignKeyEntry>?>> fetch,
        IDictionary<string, string>? localKeys = null,
        TimeSpan? refreshInterval = null)
        => new(new RemoteEdgeSignKeyOptions
        {
            FetchKeys = fetch,
            LocalKeys = localKeys,
            RefreshInterval = refreshInterval ?? TimeSpan.FromMinutes(10),
        });


    private static RemoteEdgeSignKeyProvider PolicyProvider(
        Func<CancellationToken, Task<IReadOnlyList<EdgeClientPolicy>?>> fetch,
        IDictionary<string, string>? localKeys = null,
        TimeSpan? refreshInterval = null)
        => new(new RemoteEdgeSignKeyOptions
        {
            FetchClientPolicies = fetch,
            LocalKeys = localKeys,
            RefreshInterval = refreshInterval ?? TimeSpan.FromMinutes(10),
        });

    private static void AssertInvalidPolicyRejected(EdgeClientPolicy? invalidPolicy)
    {
        var provider = PolicyProvider(ct => Task.FromResult<IReadOnlyList<EdgeClientPolicy>?>([invalidPolicy!]));
        for (var i = 0; i < 100 && provider.LastFetchError is null; i++)
            Thread.Sleep(10);

        Assert.NotNull(provider.LastFetchError);
        Assert.Equal(EdgeSignKeyPoolSource.Degraded, provider.Source);
        Assert.Null(provider.GetClientPolicy(invalidPolicy?.ClientId ?? "null-entry"));
        provider.Dispose();
    }

    private static void WaitLoaded(RemoteEdgeSignKeyProvider provider)
    {
        // The probe miss triggers the synchronous first-miss pull; a few retries cover the
        // case where the constructor's fire-and-forget refresh still holds the lock.
        for (var i = 0; i < 20; i++)
        {
            provider.GetSecretKey("__probe__");
            Thread.Sleep(10);
        }
    }
}
