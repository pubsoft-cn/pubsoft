using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PubSoft.Caching;
using PubSoft.ClientCapabilities;
using PubSoft.ClientCapabilities.EntityFrameworkCore;
using PubSoft.Core;
using Xunit;

namespace PubSoft.Security.Tests;

/// <summary>EF store wave over Sqlite: roundtrip shapes, write-path invalidation, lenient reads.</summary>
public sealed class ClientCapabilityEfStoreTests
{
    private sealed class CapabilityDbContext(DbContextOptions<CapabilityDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.ConfigurePubSoftClientCapabilityState();
    }

    private static async Task<(ServiceProvider Provider, SqliteConnection Connection)> CreateHostAsync(ICache? cache = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<CapabilityDbContext>(builder => builder.UseSqlite(connection));
        services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(1));
        if (cache is not null)
            services.AddSingleton(cache);
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CapabilityDbContext>();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return (provider, connection);
    }

    private static EfCoreClientCapabilityGrantStore<CapabilityDbContext> StoreFor(
        ServiceProvider provider, ICache? cache = null) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IIdGenerator>(),
            cache,
            Options.Create(new ClientCapabilityOptions()));

    private static ClientCapabilityGrant Grant(string clientCode = "orders", string[]? actions = null) => new()
    {
        ClientCode = clientCode,
        IsEnabled = true,
        Actions = actions ?? ["wallet.consume", "wallet.refund"],
        Dimensions = new Dictionary<string, IReadOnlyList<string>> { ["merchant"] = ["42", "43"] },
        Remark = "test grant",
    };

    [Fact]
    public async Task UpsertThenGetRoundTrips()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        await store.UpsertAsync(Grant(), TestContext.Current.CancellationToken);
        var read = await store.GetAsync("orders", TestContext.Current.CancellationToken);

        Assert.NotNull(read);
        Assert.Equal("orders", read!.ClientCode);
        Assert.Equal(["wallet.consume", "wallet.refund"], read.Actions);
        Assert.Equal(["42", "43"], read.Dimensions!["merchant"]);
        Assert.Equal("test grant", read.Remark);
    }

    [Fact]
    public async Task UpsertReplacesWholeRow()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        await store.UpsertAsync(Grant(), TestContext.Current.CancellationToken);
        await store.UpsertAsync(Grant() with { Actions = ["wallet.query"], IsEnabled = false, Dimensions = null }, TestContext.Current.CancellationToken);
        var read = await store.GetAsync("orders", TestContext.Current.CancellationToken);

        Assert.NotNull(read);
        Assert.False(read!.IsEnabled);
        Assert.Equal(["wallet.query"], read.Actions);
        Assert.Null(read.Dimensions);
    }

    [Fact]
    public async Task DeleteRemovesRow()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        await store.UpsertAsync(Grant(), TestContext.Current.CancellationToken);
        await store.DeleteAsync("orders", TestContext.Current.CancellationToken);
        Assert.Null(await store.GetAsync("orders", TestContext.Current.CancellationToken));
        // deletion of an absent row is a no-op, not an error
        await store.DeleteAsync("orders", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WriteInvalidatesEvaluatorCacheEntry()
    {
        var cache = new MemoryCache();
        var (provider, connection) = await CreateHostAsync(cache);
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider, cache);

        // seed a stale cache entry as the evaluator would
        var key = ClientCapabilityCacheKeys.For(new ClientCapabilityOptions().CacheKeyPrefix, "orders");
        await cache.SetAsync(key, new object(), TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);

        await store.UpsertAsync(Grant(), TestContext.Current.CancellationToken);
        Assert.False(await cache.ExistsAsync(key, TestContext.Current.CancellationToken));

        await cache.SetAsync(key, new object(), TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);
        await store.DeleteAsync("orders", TestContext.Current.CancellationToken);
        Assert.False(await cache.ExistsAsync(key, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteRejectsInvalidGrants()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync(
            new ClientCapabilityGrant { ClientCode = "", Actions = [] }, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpsertAsync(
            new ClientCapabilityGrant { ClientCode = "ok", Actions = ["", "fine"] }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MalformedRowJsonReadsAsEmptyListsWhichFailClosed()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        // hand-edited row outside the first-class write path - lenient read degrades to empty,
        // and empty actions fail closed at evaluation rather than crashing enforcement
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CapabilityDbContext>();
            context.Set<ClientCapabilityGrantRecord>().Add(new ClientCapabilityGrantRecord
            {
                Id = 99,
                ClientCode = "broken",
                IsEnabled = true,
                ActionsJson = "not-json{{{",
                DimensionsJson = "{bad dimensions",
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var read = await store.GetAsync("broken", TestContext.Current.CancellationToken);
        Assert.NotNull(read);
        Assert.Empty(read!.Actions);
        Assert.Null(read.Dimensions);

        var decision = ClientCapabilityEvaluation.Evaluate(read, "broken", "wallet.consume");
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public async Task EvaluationOverStoredGrantAdmitsAndDenies()
    {
        var (provider, connection) = await CreateHostAsync();
        await using var _ = provider; await using var __ = connection;
        var store = StoreFor(provider);

        await store.UpsertAsync(Grant(), TestContext.Current.CancellationToken);
        var read = await store.GetAsync("orders", TestContext.Current.CancellationToken);

        Assert.True(ClientCapabilityEvaluation.Evaluate(read, "orders", "wallet.consume",
            new Dictionary<string, string?> { ["merchant"] = "42" }).IsAllowed);
        Assert.False(ClientCapabilityEvaluation.Evaluate(read, "orders", "wallet.consume",
            new Dictionary<string, string?> { ["merchant"] = "99" }).IsAllowed);
        Assert.False(ClientCapabilityEvaluation.Evaluate(read, "orders", "wallet.payout",
            new Dictionary<string, string?> { ["merchant"] = "42" }).IsAllowed);
    }

    [Fact]
    public async Task DiRegistrationResolvesStore()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<CapabilityDbContext>(builder => builder.UseSqlite(connection));
        services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(1));
        services.AddLogging();
        services.AddPubSoftMemoryCache();
        services.AddPubSoftEfCoreClientCapabilityStore<CapabilityDbContext>();
        var provider = services.BuildServiceProvider();
        await using var _ = provider; await using var __ = connection;

        var store = provider.GetRequiredService<IClientCapabilityGrantStore>();
        Assert.IsType<EfCoreClientCapabilityGrantStore<CapabilityDbContext>>(store);
    }
}
