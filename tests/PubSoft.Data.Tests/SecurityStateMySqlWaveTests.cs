using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Core;
using PubSoft.Core.Tests;
using PubSoft.Security;
using PubSoft.Security.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Data.Tests;

/// <summary>EF security stores against real MySQL: atomic consume, restart persistence, prune.</summary>
public sealed class SecurityStateMySqlWaveTests
{
    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_MYSQL")))
                Skip = "Set PUBSOFT_MYSQL to run MySQL provider integration tests.";
        }
    }

    private sealed class SecurityDbContext(DbContextOptions<SecurityDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftSecurityState();
        }
    }

    private sealed class SecurityProviderFixture(
        IsolatedMySqlDatabase database,
        ServiceProvider provider) : IAsyncDisposable
    {
        public ServiceProvider Provider { get; } = provider;

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Provider.DisposeAsync();
            }
            finally
            {
                await database.DisposeAsync();
            }
        }
    }

    private static async Task<SecurityProviderFixture> CreateProviderAsync()
    {
        var database = await IsolatedMySqlDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddDbContext<SecurityDbContext>(builder => builder.UseMySQL(database.ConnectionString));
        var provider = services.BuildServiceProvider();
        var fixture = new SecurityProviderFixture(database, provider);
        try
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SecurityDbContext>().Database.EnsureCreatedAsync();
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    private static EfCoreRefreshTokenFamilyStore<SecurityDbContext> FamilyStore(ServiceProvider provider)
        => new(provider.GetRequiredService<IServiceScopeFactory>(), new SnowflakeIdGenerator(1));

    private static EfCoreTokenDenylist<SecurityDbContext> Denylist(ServiceProvider provider)
        => new(provider.GetRequiredService<IServiceScopeFactory>(), new SnowflakeIdGenerator(1));

    private static EfCoreSubjectRevocationEpochStore<SecurityDbContext> Epochs(ServiceProvider provider)
        => new(provider.GetRequiredService<IServiceScopeFactory>(), new SnowflakeIdGenerator(1));

    [MySqlFact]
    public async Task RotateThenReuseRevokesFamily()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var service = new RefreshTokenFamilyService(FamilyStore(provider), new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMinutes(10) });

        var issue = await service.IssueAsync("subject-mysql");
        var rotated = await service.RotateAsync(issue.Token);
        Assert.Equal(RefreshRotationVerdict.Rotated, rotated.Verdict);

        var replay = await service.RotateAsync(issue.Token);
        Assert.Equal(RefreshRotationVerdict.ReuseDetected, replay.Verdict);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(rotated.NewToken!)).Verdict);
    }

    [MySqlFact]
    public async Task ConcurrentConsumesResolveToSingleWinner()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var store = FamilyStore(provider);
        var service = new RefreshTokenFamilyService(store);
        var issue = await service.IssueAsync("subject-race");
        var hash = TokenDenyIds.ForToken(issue.Token);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TryConsumeAsync(hash).AsTask()));
        Assert.Equal(1, results.Count(result => result == RefreshConsumeResult.Consumed));
        Assert.All(results.Where(result => result != RefreshConsumeResult.Consumed), result => Assert.Equal(RefreshConsumeResult.AlreadyConsumed, result));
    }

    [MySqlFact]
    public async Task RevokeSubjectKillsAllFamilies()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var service = new RefreshTokenFamilyService(FamilyStore(provider));
        var a = await service.IssueAsync("subject-all");
        var b = await service.IssueAsync("subject-all");
        var other = await service.IssueAsync("subject-other");

        Assert.Equal(2, await service.RevokeSubjectAsync("subject-all"));
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(a.Token)).Verdict);
        Assert.Equal(RefreshRotationVerdict.FamilyRevoked, (await service.RotateAsync(b.Token)).Verdict);
        Assert.Equal(RefreshRotationVerdict.Rotated, (await service.RotateAsync(other.Token)).Verdict);
    }

    [MySqlFact]
    public async Task DenylistPersistsAcrossStoreInstances()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var id = TokenDenyIds.ForToken("restart-sensitive-token");
        await Denylist(provider).DenyAsync(new TokenDenyEntry(id, "subject-1", DateTimeOffset.UtcNow + TimeSpan.FromMinutes(30), "logout"));

        // a fresh store instance over a fresh scope = post-restart read
        Assert.True(await Denylist(provider).IsDeniedAsync(id));
        Assert.False(await Denylist(provider).IsDeniedAsync(TokenDenyIds.ForToken("other-token")));
    }

    [MySqlFact]
    public async Task RepeatedDenySameTokenIdIsIdempotentUpsert()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var id = TokenDenyIds.ForToken("retry-denied-token");
        var denylist = Denylist(provider);

        await denylist.DenyAsync(new TokenDenyEntry(id, "subject-1", DateTimeOffset.UtcNow + TimeSpan.FromMinutes(30), "logout"));
        await denylist.DenyAsync(new TokenDenyEntry(id, "subject-1", DateTimeOffset.UtcNow + TimeSpan.FromMinutes(30), "retry"));

        Assert.True(await denylist.IsDeniedAsync(id));
    }

    [MySqlFact]
    public async Task DenylistEntryStopsMatchingAfterExpiry()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var id = TokenDenyIds.ForToken("expiring-token");
        var denylist = Denylist(provider);
        await denylist.DenyAsync(new TokenDenyEntry(id, null, DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2), null));
        Assert.True(await denylist.IsDeniedAsync(id));
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.False(await denylist.IsDeniedAsync(id));
    }

    [MySqlFact]
    public async Task PruneExpiredDeletesDeadRows()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var store = FamilyStore(provider);
        var denylist = Denylist(provider);
        var service = new RefreshTokenFamilyService(store, new RefreshTokenFamilyOptions { TokenLifetime = TimeSpan.FromMilliseconds(500) });
        await service.IssueAsync("subject-prune");
        await denylist.DenyAsync(new TokenDenyEntry("prune-id", null, DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(500), null));
        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.Equal(1, await denylist.PruneExpiredAsync());
        Assert.Equal(1, await store.PruneExpiredAsync());
    }

    [MySqlFact]
    public async Task EpochPersistsAcrossStoreInstances()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var epoch = DateTimeOffset.UtcNow;
        await Epochs(provider).SetEpochAsync("sub:mysql-epoch", epoch, epoch.AddDays(31));

        // a fresh store instance over a fresh scope = post-restart read
        var stored = await Epochs(provider).GetEpochAsync("sub:mysql-epoch");
        Assert.NotNull(stored);
        Assert.Equal(epoch.ToUnixTimeSeconds(), stored.Value.ToUnixTimeSeconds());
        Assert.Null(await Epochs(provider).GetEpochAsync("sub:mysql-never-revoked"));
    }

    [MySqlFact]
    public async Task EpochWritesAreMonotone()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var later = DateTimeOffset.UtcNow;
        var earlier = later.AddMinutes(-5);
        var epochs = Epochs(provider);

        await epochs.SetEpochAsync("sub:mysql-monotone", later, later.AddDays(31));
        await epochs.SetEpochAsync("sub:mysql-monotone", earlier, earlier.AddDays(31));
        Assert.Equal(later.ToUnixTimeSeconds(), (await epochs.GetEpochAsync("sub:mysql-monotone"))!.Value.ToUnixTimeSeconds());

        await epochs.SetEpochAsync("sub:mysql-monotone", later.AddMinutes(5), later.AddDays(31));
        Assert.Equal(later.AddMinutes(5).ToUnixTimeSeconds(), (await epochs.GetEpochAsync("sub:mysql-monotone"))!.Value.ToUnixTimeSeconds());
    }

    [MySqlFact]
    public async Task EpochConcurrentForwardWritesConvergeOnLaterEpoch()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var baseMoment = DateTimeOffset.UtcNow;
        var epochs = Epochs(provider);

        // racing revocations from multiple replicas: the later epoch must hold the line
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            Epochs(provider).SetEpochAsync("sub:mysql-race", baseMoment.AddSeconds(index), baseMoment.AddDays(31)).AsTask()));

        Assert.Equal(baseMoment.AddSeconds(7).ToUnixTimeSeconds(),
            (await epochs.GetEpochAsync("sub:mysql-race"))!.Value.ToUnixTimeSeconds());
    }

    [MySqlFact]
    public async Task EpochStopsMatchingAfterExpiry()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var epoch = DateTimeOffset.UtcNow.AddSeconds(-5);
        var epochs = Epochs(provider);
        await epochs.SetEpochAsync("sub:mysql-expiring", epoch, DateTimeOffset.UtcNow.AddSeconds(2));
        Assert.NotNull(await epochs.GetEpochAsync("sub:mysql-expiring"));
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Null(await epochs.GetEpochAsync("sub:mysql-expiring"));
    }

    [MySqlFact]
    public async Task PruneExpiredDeletesDeadEpochRows()
    {
        await using var fixture = await CreateProviderAsync();
        var provider = fixture.Provider;
        var epoch = DateTimeOffset.UtcNow.AddMilliseconds(-500);
        var epochs = Epochs(provider);
        await epochs.SetEpochAsync("sub:mysql-prune", epoch, DateTimeOffset.UtcNow.AddMilliseconds(500));
        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.Equal(1, await epochs.PruneExpiredAsync());
    }

    [Fact]
    public void RegistrationsSwapContractImplementations()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SecurityDbContext>(builder => builder.UseMySQL("Server=localhost;Database=x;User=x;Password=x"));
        services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(1));
        services.AddPubSoftEfCoreRefreshTokenFamilyStore<SecurityDbContext>();
        services.AddPubSoftEfCoreTokenDenylist<SecurityDbContext>();
        services.AddPubSoftEfCoreSubjectRevocationEpochStore<SecurityDbContext>();
        var provider = services.BuildServiceProvider();
        Assert.IsType<EfCoreRefreshTokenFamilyStore<SecurityDbContext>>(provider.GetRequiredService<IRefreshTokenFamilyStore>());
        Assert.IsType<EfCoreTokenDenylist<SecurityDbContext>>(provider.GetRequiredService<ITokenDenylist>());
        Assert.IsType<EfCoreSubjectRevocationEpochStore<SecurityDbContext>>(provider.GetRequiredService<ISubjectRevocationEpochStore>());
    }
}
