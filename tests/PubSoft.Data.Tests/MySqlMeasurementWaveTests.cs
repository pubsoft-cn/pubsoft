using PubSoft.Auditing.EntityFrameworkCore;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Messaging.Outbox;
using PubSoft.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Measurement tests against a real MySQL 8.4 instance — they exist to put numbers
/// on audit findings (per-record update throughput, keyword query cost) rather than
/// to assert a hard SLO. Results are appended to the internal repro file; assertions
/// are sanity-level only so CI hardware variance cannot flake the suite.
/// </summary>
public sealed class MySqlMeasurementWaveTests
{
    private static readonly string ResultsFile =
        Path.Combine(FindRepoRoot(), "internal", "repro", "measurements.md");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PubSoft.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }

    private static void Record(string line)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ResultsFile)!);
        File.AppendAllText(ResultsFile, line + Environment.NewLine);
    }

    [MySqlFact]
    public async Task MySql84_OutboxStorePerRecordCompleteThroughput()
    {
        const int Total = 300;
        await using var database = await IsolatedMySqlDatabase.CreateAsync();
        var options = CreateOptions(database.ConnectionString);

        await using (var setup = new MeasurementDbContext(options, new TestTenantContext(73)))
        {
            await setup.Database.EnsureCreatedAsync();
            var publisher = new EfCoreOutboxPublisher<MeasurementDbContext>(setup, PubSoft.Testing.TestIds.Shared);
            for (var i = 0; i < Total; i++)
                await publisher.PublishAsync(new TestEvent(i), "tests.measure.v1");
            await setup.SaveChangesAsync();
        }

        var claimed = 0;
        var delivered = 0;
        var claimSw = Stopwatch.StartNew();
        var pending = new List<OutboxMessage>();
        while (claimed < Total)
        {
            await using var context = new MeasurementDbContext(options, new TestTenantContext(73));
            var store = new EfCoreOutboxStore<MeasurementDbContext>(context);
            var batch = await store.ClaimBatchAsync();
            pending.AddRange(batch);
            claimed += batch.Count;
            if (batch.Count == 0) break;
        }
        claimSw.Stop();

        var deliverSw = Stopwatch.StartNew();
        await using (var context = new MeasurementDbContext(options, new TestTenantContext(73)))
        {
            var store = new EfCoreOutboxStore<MeasurementDbContext>(context);
            foreach (var message in pending)
                delivered += await store.MarkDeliveredAsync(message.Id, message.LeaseToken!.Value) ? 1 : 0;
        }
        deliverSw.Stop();

        Record(
            $"- {DateTime.UtcNow:u} outbox: claim {claimed} in {claimSw.ElapsedMilliseconds}ms; " +
            $"per-record complete {delivered} in {deliverSw.ElapsedMilliseconds}ms " +
            $"({deliverSw.ElapsedMilliseconds / (double)Math.Max(delivered, 1):F2}ms/op, " +
            $"{delivered * 1000.0 / Math.Max(deliverSw.ElapsedMilliseconds, 1):F0} ops/s)");
        Assert.Equal(Total, delivered);
    }

    [MySqlFact]
    public async Task MySql84_AuditKeywordQueryCost()
    {
        const int Rows = 10_000;
        await using var database = await IsolatedMySqlDatabase.CreateAsync();
        var options = CreateOptions(database.ConnectionString);

        await using (var setup = new MeasurementDbContext(options, new TestTenantContext(73)))
        {
            await setup.Database.EnsureCreatedAsync();
            for (var i = 0; i < Rows; i++)
            {
                setup.AuditLogs.Add(new AuditLogRecord
                {
                    Id = PubSoft.Testing.TestIds.Next(),
                    TenantId = 73,
                    StartedAt = DateTimeOffset.UtcNow.AddSeconds(-i),
                    HttpMethod = "GET",
                    RequestPath = $"/api/items/{i % 500}",
                    ClientIp = "10.0.0.1",
                    Success = true,
                    StatusCode = 200,
                    DurationMilliseconds = i % 40,
                    Category = "http",
                    Action = "read",
                    TargetType = "Item",
                    TargetId = i.ToString(),
                    TargetName = $"item-{i % 997}",
                    Detail = i % 100 == 0 ? "cache miss on shard-alpha payload" : $"detail {i}",
                });
                if (i % 2000 == 1999) await setup.SaveChangesAsync();
            }
            await setup.SaveChangesAsync();
        }

        await using var context = new MeasurementDbContext(options, new TestTenantContext(73));
        var query = new AuditLogQueryService<MeasurementDbContext>(context);

        async Task<double> TimeAsync(Func<Task<int>> run, int iterations)
        {
            await run(); // warm
            var sw = Stopwatch.StartNew();
            var total = 0;
            for (var i = 0; i < iterations; i++) total += await run();
            sw.Stop();
            return sw.ElapsedMilliseconds / (double)iterations;
        }

        var substringWithCount = await TimeAsync(
            () => query.GetListAsync(keyword: "shard-alpha").ContinueWith(t => t.Result.Items.Count), 5);
        var substringNoCount = await TimeAsync(
            () => query.GetListAsync(keyword: "shard-alpha", includeTotalCount: false).ContinueWith(t => t.Result.Items.Count), 5);
        var prefixWithCount = await TimeAsync(
            () => query.GetListAsync(keyword: "cache", keywordMatch: AuditKeywordMatch.Prefix).ContinueWith(t => t.Result.Items.Count), 5);
        var plainListWithCount = await TimeAsync(
            () => query.GetListAsync().ContinueWith(t => t.Result.Items.Count), 5);

        Record(
            $"- {DateTime.UtcNow:u} audit on {Rows} rows: substring+count {substringWithCount:F1}ms, " +
            $"substring nocount {substringNoCount:F1}ms, prefix+count {prefixWithCount:F1}ms, " +
            $"plain+count {plainListWithCount:F1}ms");
        Assert.True(true); // numbers are the deliverable; SLO decisions documented in the audit trail
    }

    private static DbContextOptions<MeasurementDbContext> CreateOptions(string connectionString)
        => new DbContextOptionsBuilder<MeasurementDbContext>().UseMySQL(connectionString).Options;

    private sealed class MeasurementDbContext(
        DbContextOptions<MeasurementDbContext> options,
        ITenantContext tenantContext) : PubSoftDbContext(options, tenantContext)
    {
        public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
        public DbSet<AuditLogRecord> AuditLogs => Set<AuditLogRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftOutbox();
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }

    private sealed record TestEvent(int Id);

    private sealed class TestTenantContext(long? tenantId) : ITenantContext
    {
        public long? TenantId => tenantId;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PUBSOFT_MYSQL")))
                Skip = "Set PUBSOFT_MYSQL to run MySQL integration tests.";
        }
    }
}
