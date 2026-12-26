using Microsoft.Extensions.Options;
using PubSoft.Caching;
using PubSoft.ClientCapabilities;
using Xunit;


namespace PubSoft.Security.Tests;

public sealed class ClientCapabilityEvaluationTests
{
    private static ClientCapabilityGrant Grant(
        bool enabled = true,
        IReadOnlyList<string>? actions = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? dimensions = null) => new()
        {
            ClientCode = "orders",
            IsEnabled = enabled,
            Actions = actions ?? ["wallet.consume"],
            Dimensions = dimensions,
        };

    [Fact]
    public void MissingGrantDenies()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(null, "orders", "wallet.consume");
        Assert.False(decision.IsAllowed);
        Assert.Contains("no capability grant", decision.Denial!.Reason);
    }

    [Fact]
    public void DisabledGrantDenies()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(enabled: false), "orders", "wallet.consume");
        Assert.False(decision.IsAllowed);
        Assert.Contains("disabled", decision.Denial!.Reason);
    }

    [Fact]
    public void EmptyActionListDeniesEverything()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(actions: []), "orders", "wallet.consume");
        Assert.False(decision.IsAllowed);
        Assert.Contains("no actions registered", decision.Denial!.Reason);
    }

    [Fact]
    public void UnlistedActionDenies()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(), "orders", "wallet.refund");
        Assert.False(decision.IsAllowed);
        Assert.Contains("wallet.refund", decision.Denial!.Reason);
    }

    [Fact]
    public void ListedActionAdmits()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(), "orders", "wallet.consume");
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void WildcardActionAdmitsAnything()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(actions: ["*"]), "orders", "anything.at.all");
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void MatchingIsOrdinalNotCaseInsensitive()
    {
        // the action vocabulary is a contract - case-insensitive matching would breed sloppy registrations
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(), "orders", "Wallet.Consume");
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void AbsentDimensionIsUnconstrained()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(Grant(), "orders", "wallet.consume", new Dictionary<string, string?>
        {
            ["merchant"] = "42",
        });
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void ConfiguredDimensionWithEmptyListDenies()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(
            Grant(dimensions: new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = [] }),
            "orders", "wallet.consume", new Dictionary<string, string?> { ["merchant"] = "42" });
        Assert.False(decision.IsAllowed);
        Assert.Contains("empty list", decision.Denial!.Reason);
    }

    [Fact]
    public void ConfiguredDimensionWithoutRequestValueDenies()
    {
        // the caller cannot prove it is in scope - fail closed
        var decision = ClientCapabilityEvaluation.Evaluate(
            Grant(dimensions: new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42"] }),
            "orders", "wallet.consume", dimensionValues: null);
        Assert.False(decision.IsAllowed);
        Assert.Contains("does not supply", decision.Denial!.Reason);
    }

    [Fact]
    public void DimensionValueMismatchDenies()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(
            Grant(dimensions: new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42"] }),
            "orders", "wallet.consume", new Dictionary<string, string?> { ["merchant"] = "43" });
        Assert.False(decision.IsAllowed);
        Assert.Contains("does not allow value '43'", decision.Denial!.Reason);
    }

    [Fact]
    public void DimensionValueMatchAdmits()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(
            Grant(dimensions: new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42", "43"] }),
            "orders", "wallet.consume", new Dictionary<string, string?> { ["merchant"] = "43" });
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void DimensionWildcardAdmitsAnyValue()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(
            Grant(dimensions: new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["*"] }),
            "orders", "wallet.consume", new Dictionary<string, string?> { ["merchant"] = "anything" });
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void DenialCarriesStructuredEvidence()
    {
        var decision = ClientCapabilityEvaluation.Evaluate(null, "orders", "wallet.refund");
        Assert.Equal("orders", decision.Denial!.ClientCode);
        Assert.Equal("wallet.refund", decision.Denial.Action);
        Assert.False(string.IsNullOrWhiteSpace(decision.Denial.Reason));
    }

    [Fact]
    public void GrantValidationRejectsBadShapes()
    {
        Assert.Throws<ArgumentException>(() => new ClientCapabilityGrant { ClientCode = "", Actions = [] }.Validate());
        Assert.Throws<ArgumentException>(() => new ClientCapabilityGrant { ClientCode = "ok", Actions = [""] }.Validate());
        Assert.Throws<ArgumentException>(() => new ClientCapabilityGrant
        {
            ClientCode = "ok",
            Actions = [],
            Dimensions = new Dictionary<string, IReadOnlyList<string>> { [""] = [] },
        }.Validate());
        // a clean grant passes - including empty actions (zero-seed is a valid, deny-everything registration)
        new ClientCapabilityGrant { ClientCode = "ok", Actions = [] }.Validate();
    }

    [Fact]
    public async Task EvaluatorCachesNegativeResults()
    {
        var store = new CountingStore(grant: null);
        var evaluator = new ClientCapabilityEvaluator(store, new MemoryCache(), Options.Create(new ClientCapabilityOptions()));

        await evaluator.CheckAsync("ghost", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        await evaluator.CheckAsync("ghost", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        // unregistered callers are exactly the population a gate keeps out - negative results must
        // cache too, or every rejected attempt hits the store
        Assert.Equal(1, store.GetCount);
    }

    [Fact]
    public async Task EvaluatorCachesPositiveResultsWithinLifetime()
    {
        var store = new CountingStore(Grant());
        var evaluator = new ClientCapabilityEvaluator(store, new MemoryCache(), Options.Create(new ClientCapabilityOptions()));

        var first = await evaluator.CheckAsync("orders", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        var second = await evaluator.CheckAsync("orders", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(first.IsAllowed);
        Assert.True(second.IsAllowed);
        Assert.Equal(1, store.GetCount);
    }

    [Fact]
    public async Task EvaluatorFallsThroughToStoreWhenCacheFails()
    {
        // the cache is an optimization, never part of the trust chain: outage degrades latency, not posture
        var store = new CountingStore(Grant());
        var evaluator = new ClientCapabilityEvaluator(store, new FailingCache(), Options.Create(new ClientCapabilityOptions()));

        var decision = await evaluator.CheckAsync("orders", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(decision.IsAllowed);
        Assert.True(store.GetCount > 0);
    }

    private sealed class CountingStore(ClientCapabilityGrant? grant) : IClientCapabilityGrantStore
    {
        public int GetCount;

        public Task<ClientCapabilityGrant?> GetAsync(string clientCode, CancellationToken cancellationToken = default)
        {
            GetCount++;
            return Task.FromResult(grant is not null && grant.ClientCode == clientCode ? grant : null);
        }

        public Task UpsertAsync(ClientCapabilityGrant grant, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string clientCode, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task EvaluatorCacheEntriesSurviveJsonSerialization()
    {
        // the cache boundary crosses process boundaries in Redis deployments: entries must
        // roundtrip through System.Text.Json, or every request would silently degrade to store hits
        var store = new CountingStore(Grant());
        var evaluator = new ClientCapabilityEvaluator(store, new JsonPassThroughCache(new MemoryCache()), Options.Create(new ClientCapabilityOptions()));

        var first = await evaluator.CheckAsync("orders", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        var second = await evaluator.CheckAsync("orders", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(first.IsAllowed);
        Assert.True(second.IsAllowed);
        Assert.Equal(1, store.GetCount); // second read served from the deserialized snapshot

        var negative = await evaluator.CheckAsync("ghost", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        await evaluator.CheckAsync("ghost", "wallet.consume", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(negative.IsAllowed);
        Assert.Equal(2, store.GetCount); // negative snapshot roundtripped too
    }

    private sealed class FailingCache : ICache
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class => throw new InvalidOperationException("cache down");
        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class => throw new InvalidOperationException("cache down");
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException("cache down");
        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException("cache down");
        public Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class => throw new InvalidOperationException("cache down");
        public Task<Dictionary<string, T?>> GetManyAsync<T>(IEnumerable<string> keys, CancellationToken cancellationToken = default) where T : class => throw new InvalidOperationException("cache down");
        public Task SetManyAsync<T>(IEnumerable<KeyValuePair<string, T>> items, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class => throw new InvalidOperationException("cache down");
        public Task RemoveManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default) => throw new InvalidOperationException("cache down");
        public Task RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default) => throw new InvalidOperationException("cache down");
    }

    // Serializes every payload through System.Text.Json like the Redis-backed cache does -
    // entries that cannot roundtrip surface here instead of in production.
    private sealed class JsonPassThroughCache(ICache inner) : ICache
    {
        public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
        {
            var json = await inner.GetAsync<string>(key, cancellationToken);
            return json is null ? null : System.Text.Json.JsonSerializer.Deserialize<T>(json);
        }

        public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class
            => await inner.SetAsync(key, System.Text.Json.JsonSerializer.Serialize(value), expiry, cancellationToken);

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => inner.RemoveAsync(key, cancellationToken);
        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

        public async Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class
        {
            var existing = await GetAsync<T>(key, cancellationToken);
            if (existing is not null)
                return existing;
            var value = await factory();
            await SetAsync(key, value, expiry, cancellationToken);
            return value;
        }

        public Task<Dictionary<string, T?>> GetManyAsync<T>(IEnumerable<string> keys, CancellationToken cancellationToken = default) where T : class => throw new NotImplementedException();
        public Task SetManyAsync<T>(IEnumerable<KeyValuePair<string, T>> items, TimeSpan? expiry = null, CancellationToken cancellationToken = default) where T : class => throw new NotImplementedException();
        public Task RemoveManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
