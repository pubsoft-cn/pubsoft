using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using PubSoft.Testing;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboxWorkerStatusTests
{
    [Fact]
    public void TrackerCountsConsecutivePollFailuresAndResetsOnSuccess()
    {
        var time = new TestTimeProvider(DateTimeOffset.UtcNow);
        var tracker = new OutboxWorkerStatusTracker(time);
        tracker.RecordPollStarted();
        tracker.RecordPollFailure("InvalidOperationException");
        tracker.RecordPollStarted();
        tracker.RecordPollFailure("TimeoutException");
        var snapshot = tracker.Snapshot();
        Assert.Equal(2, snapshot.ConsecutivePollFailures);
        Assert.Equal("TimeoutException", snapshot.LastErrorType);
        Assert.Equal(2, snapshot.TotalPolls);
        Assert.Equal(time.GetUtcNow(), snapshot.LastPollCompletedUtc);
        tracker.RecordPollStarted();
        tracker.RecordPollSucceeded();
        snapshot = tracker.Snapshot();
        Assert.Equal(0, snapshot.ConsecutivePollFailures);
        Assert.Equal("TimeoutException", snapshot.LastErrorType);
    }

    [Fact]
    public void TrackerRejectsNegativeBatchCountsAndBlankErrorTypes()
    {
        var tracker = new OutboxWorkerStatusTracker();
        Assert.Throws<ArgumentOutOfRangeException>(() => tracker.RecordBatchCompleted(-1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => tracker.RecordBatchCompleted(0, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => tracker.RecordBatchCompleted(0, 0, -1));
        Assert.Throws<ArgumentException>(() => tracker.RecordPollFailure(""));
    }

    [Fact]
    public async Task WorkerLogsSingleAmbientScopeTopologyAsAWarning()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var logger = new RecordingLogger<OutboxBackgroundService>();
        var worker = new OutboxBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new OutboxOptions { PollInterval = TimeSpan.FromHours(1) },
            logger);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitForLogAsync(logger, entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("one ambient tenant partition", StringComparison.Ordinal)
            && entry.Message.Contains("tenant enumeration is disabled", StringComparison.Ordinal));
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("one ambient tenant partition", StringComparison.Ordinal)
            && entry.Message.Contains("tenant enumeration is disabled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WorkerLogsCatalogTenantTopologyAndHostPartitionExclusion()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var tenantProvider = new TenantOutboxScopeProvider(
            scopeFactory,
            new ScopedTenantOutboxScopeInitializer(),
            new TenantOutboxScopeOptions { IncludeHostScope = false, MaxTenantsPerPoll = 7 });
        var logger = new RecordingLogger<OutboxBackgroundService>();
        var worker = new OutboxBackgroundService(
            scopeFactory,
            new OutboxOptions { PollInterval = TimeSpan.FromHours(1) },
            logger,
            tenantProvider);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitForLogAsync(logger, entry =>
            entry.Level == LogLevel.Information
            && entry.Message.Contains("catalog tenant enumeration enabled", StringComparison.Ordinal));
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Information
            && entry.Message.Contains("catalog tenant enumeration enabled", StringComparison.Ordinal)
            && entry.Message.Contains("IncludeHostScope=False", StringComparison.Ordinal)
            && entry.Message.Contains("MaxTenantsPerPoll=7", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("host partition is not included", StringComparison.Ordinal));
    }

    [Fact]
    public void TrackerSnapshotIsIndependentOfLaterMutations()
    {
        var tracker = new OutboxWorkerStatusTracker();
        tracker.RecordBatchCompleted(2, 1, 1);
        var first = tracker.Snapshot();
        tracker.RecordBatchCompleted(3, 3, 0);
        Assert.Equal(1, first.TotalDelivered);
        Assert.Equal(1, first.TotalDispatchFailures);
        var second = tracker.Snapshot();
        Assert.Equal(4, second.TotalDelivered);
        Assert.Equal(3, second.LastBatchClaimedCount);
    }

    [Fact]
    public async Task WorkerReportsDeliveredBatchesIntoSingletonTracker()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"status-outbox-{TestIds.Next():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared
        }.ToString();
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync(TestContext.Current.CancellationToken);
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddDbContext<OutboxDbContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton(dispatched);
        services.AddSingleton<ITenantContext>(new NullTenantContext());
        services.AddScoped<IOutboxDispatcher, SignalingOutboxDispatcher>();
        services.AddPubSoftOutbox<OutboxDbContext>(options => options.PollInterval = TimeSpan.FromHours(1));
        services.AddPubSoftOutboxWorker();
        await using var provider = services.BuildServiceProvider();
        await using (var setupScope = provider.CreateAsyncScope())
        {
            var context = setupScope.ServiceProvider.GetRequiredService<OutboxDbContext>();
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        await using (var seedScope = provider.CreateAsyncScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<OutboxDbContext>();
            await new EfCoreOutboxPublisher<OutboxDbContext>(context, TestIds.Shared)
                .PublishAsync(new OrderPlaced(1), "orders.order-placed.v1", cancellationToken: TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxBackgroundService>());
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            OutboxWorkerStatus snapshot;
            var tracker = provider.GetRequiredService<OutboxWorkerStatusTracker>();
            do
            {
                snapshot = tracker.Snapshot();
                if (snapshot.TotalDelivered >= 1 && snapshot.LastPollCompletedUtc is not null)
                    break;
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            while (DateTime.UtcNow < deadline);
            Assert.True(snapshot.TotalDelivered >= 1, $"expected delivery, got {snapshot.TotalDelivered}");
            Assert.Equal(0, snapshot.ConsecutivePollFailures);
            Assert.Equal(1, snapshot.LastBatchClaimedCount);
            Assert.Equal(1, snapshot.LastBatchDeliveredCount);
            Assert.NotNull(snapshot.LastPollStartedUtc);
            Assert.NotNull(snapshot.LastPollCompletedUtc);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ProcessorRecordsDispatchFailures()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"status-fail-outbox-{TestIds.Next():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared
        }.ToString();
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<OutboxDbContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton<ITenantContext>(new NullTenantContext());
        services.AddScoped<IOutboxDispatcher, ThrowingOutboxDispatcher>();
        services.AddPubSoftOutbox<OutboxDbContext>(options => options.PollInterval = TimeSpan.FromHours(1));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await new EfCoreOutboxPublisher<OutboxDbContext>(context, TestIds.Shared)
            .PublishAsync(new OrderPlaced(1), "orders.order-placed.v1", cancellationToken: TestContext.Current.CancellationToken);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var processor = new OutboxProcessor(
            scope.ServiceProvider.GetRequiredService<IOutboxStore>(),
            scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>(),
            statusTracker: scope.ServiceProvider.GetRequiredService<OutboxWorkerStatusTracker>());
        var delivered = await processor.ProcessBatchAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, delivered);
        var snapshot = scope.ServiceProvider.GetRequiredService<OutboxWorkerStatusTracker>().Snapshot();
        Assert.Equal(0, snapshot.TotalDelivered);
        Assert.Equal(1, snapshot.TotalDispatchFailures);
        Assert.Equal(1, snapshot.LastBatchClaimedCount);
    }

    [Fact]
    public async Task WorkerRecordsIterationLevelPollFailures()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantContext>(new NullTenantContext());
        services.AddScoped<IOutboxStore, ThrowingOutboxStore>();
        services.AddScoped<IOutboxDispatcher, ThrowingOutboxDispatcher>();
        services.AddPubSoftOutbox<OutboxDbContext>(options => options.PollInterval = TimeSpan.FromMilliseconds(20));
        services.AddPubSoftOutboxWorker();
        await using var provider = services.BuildServiceProvider();
        var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxBackgroundService>());
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var tracker = provider.GetRequiredService<OutboxWorkerStatusTracker>();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            OutboxWorkerStatus snapshot;
            do
            {
                snapshot = tracker.Snapshot();
                if (snapshot.ConsecutivePollFailures >= 2)
                    break;
                await Task.Delay(15, TestContext.Current.CancellationToken);
            }
            while (DateTime.UtcNow < deadline);
            Assert.True(snapshot.ConsecutivePollFailures >= 2, $"expected consecutive failures, got {snapshot.ConsecutivePollFailures}");
            Assert.Equal("InvalidOperationException", snapshot.LastErrorType);
            Assert.True(snapshot.TotalPolls >= 2);
            Assert.Equal(0, snapshot.TotalDelivered);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task WorkerReportsTenantScopePollFailures()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantContext>(new NullTenantContext());
        services.AddScoped<IOutboxStore, ThrowingOutboxStore>();
        services.AddScoped<IOutboxDispatcher, ThrowingOutboxDispatcher>();
        services.AddSingleton<IOutboxScopeProvider, SingleScopeOutboxScopeProvider>();
        services.AddPubSoftOutbox<OutboxDbContext>(options => options.PollInterval = TimeSpan.FromMilliseconds(20));
        services.AddPubSoftOutboxWorker();
        await using var provider = services.BuildServiceProvider();
        var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxBackgroundService>());
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var tracker = provider.GetRequiredService<OutboxWorkerStatusTracker>();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            OutboxWorkerStatus snapshot;
            do
            {
                snapshot = tracker.Snapshot();
                if (snapshot.ConsecutivePollFailures >= 2)
                    break;
                await Task.Delay(15, TestContext.Current.CancellationToken);
            }
            while (DateTime.UtcNow < deadline);
            Assert.True(snapshot.ConsecutivePollFailures >= 2, $"expected consecutive failures, got {snapshot.ConsecutivePollFailures}");
            Assert.Equal("InvalidOperationException", snapshot.LastErrorType);
            Assert.NotNull(snapshot.LastPollCompletedUtc);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task WaitForLogAsync(
        RecordingLogger<OutboxBackgroundService> logger,
        Func<(LogLevel Level, string Message), bool> predicate)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (logger.Entries.Any(predicate))
                return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Fail("Timed out waiting for the expected outbox worker topology log.");
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public ConcurrentBag<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class ThrowingOutboxStore : IOutboxStore
    {
        public Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("simulated database outage");
        public Task<bool> MarkDeliveredAsync(long messageId, Guid leaseToken, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
        public Task<bool> MarkFailedAsync(long messageId, Guid leaseToken, string errorCode, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }

    private sealed class SingleScopeOutboxScopeProvider(IServiceScopeFactory scopeFactory) : IOutboxScopeProvider
    {
        public async IAsyncEnumerable<AsyncServiceScope> CreateScopesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield return scopeFactory.CreateAsyncScope();
        }
    }

    private sealed record OrderPlaced(int OrderId);

    private sealed class OutboxDbContext(DbContextOptions<OutboxDbContext> options, ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftOutbox();
        }
    }

    private sealed class NullTenantContext : ITenantContext
    {
        public long? TenantId => null;
    }

    private sealed class SignalingOutboxDispatcher(TaskCompletionSource dispatched) : IOutboxDispatcher
    {
        public Task DispatchAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            dispatched.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingOutboxDispatcher : IOutboxDispatcher
    {
        public Task DispatchAsync(OutboxMessage message, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("simulated broker outage");
    }
}
