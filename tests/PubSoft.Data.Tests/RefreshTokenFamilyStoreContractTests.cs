using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Core;
using PubSoft.Security;
using PubSoft.Security.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Data.Tests;

public sealed class RefreshTokenFamilyStoreContractTests
{
    [Fact]
    public async Task EfCoreStore_ConcurrentConsumesResolveToSingleWinner()
    {
        await using var fixture = await SqliteSecurityFixture.CreateAsync();
        var store = fixture.CreateStore();
        var hash = await SaveTokenAsync(store, "ef-race");

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => store.TryConsumeAsync(hash).AsTask()));

        Assert.Single(results, result => result == RefreshConsumeResult.Consumed);
        Assert.Equal(15, results.Count(result => result == RefreshConsumeResult.AlreadyConsumed));
    }

    [Fact]
    public async Task EfCoreStore_RevokedFamilyCannotConsume()
    {
        await using var fixture = await SqliteSecurityFixture.CreateAsync();
        var store = fixture.CreateStore();
        var hash = await SaveTokenAsync(store, "ef-revoked");
        var record = (await store.GetByHashAsync(hash, TestContext.Current.CancellationToken))!;

        await store.RevokeFamilyAsync(record.FamilyId, DateTimeOffset.UtcNow.AddMinutes(5), TestContext.Current.CancellationToken);

        Assert.Equal(RefreshConsumeResult.FamilyRevoked, await store.TryConsumeAsync(hash, TestContext.Current.CancellationToken));
        Assert.False((await store.GetByHashAsync(hash, TestContext.Current.CancellationToken))!.Consumed);
    }


    [Fact]
    public async Task EfCoreStore_RevocationWriteFailureDoesNotDisappearAsConcurrentMarker()
    {
        await using var fixture = await SqliteSecurityFixture.CreateAsync();
        const long collidingId = 42;
        await fixture.InsertRevocationAsync(new RefreshTokenFamilyRevocationRecord
        {
            Id = collidingId,
            FamilyId = "other-family",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });
        var store = fixture.CreateStore(new FixedIdGenerator(collidingId));
        var hash = await SaveTokenAsync(store, "ef-revocation-write-failure");
        var record = (await store.GetByHashAsync(hash, TestContext.Current.CancellationToken))!;

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            store.RevokeFamilyAsync(record.FamilyId, DateTimeOffset.UtcNow.AddMinutes(5), TestContext.Current.CancellationToken).AsTask());
    }

    private static async Task<string> SaveTokenAsync(IRefreshTokenFamilyStore store, string familyId)
    {
        var now = DateTimeOffset.UtcNow;
        var hash = TokenDenyIds.ForToken("token-" + familyId + Guid.NewGuid().ToString("N"));
        await store.SaveAsync(new RefreshTokenFamilyRecord(
            hash,
            familyId,
            "contract-subject",
            now,
            now.AddMinutes(10),
            now.AddHours(1),
            Consumed: false));
        return hash;
    }

    private sealed class SqliteSecurityFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _keepAlive;
        private readonly ServiceProvider _provider;

        private SqliteSecurityFixture(SqliteConnection keepAlive, ServiceProvider provider)
        {
            _keepAlive = keepAlive;
            _provider = provider;
        }

        public static async Task<SqliteSecurityFixture> CreateAsync()
        {
            var connectionString = $"Data Source=refresh-contract-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            var keepAlive = new SqliteConnection(connectionString);
            await keepAlive.OpenAsync();
            var services = new ServiceCollection();
            services.AddDbContext<SecurityContractDbContext>(options => options.UseSqlite(connectionString));
            var provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<SecurityContractDbContext>().Database.EnsureCreatedAsync();
            return new SqliteSecurityFixture(keepAlive, provider);
        }

        public EfCoreRefreshTokenFamilyStore<SecurityContractDbContext> CreateStore(IIdGenerator? idGenerator = null)
            => new(_provider.GetRequiredService<IServiceScopeFactory>(), idGenerator ?? new SnowflakeIdGenerator(1));

        public async Task InsertRevocationAsync(RefreshTokenFamilyRevocationRecord record)
        {
            await using var scope = _provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<SecurityContractDbContext>();
            context.Set<RefreshTokenFamilyRevocationRecord>().Add(record);
            await context.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _provider.DisposeAsync();
            await _keepAlive.DisposeAsync();
        }
    }

    private sealed class FixedIdGenerator(long id) : IIdGenerator
    {
        public long NextId() => id;
    }

    private sealed class SecurityContractDbContext(DbContextOptions<SecurityContractDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftSecurityState();
        }
    }
}
