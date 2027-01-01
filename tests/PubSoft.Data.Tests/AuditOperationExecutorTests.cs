using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Auditing;
using PubSoft.Auditing.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AuditOperationExecutorTests
{
    private static AuditOperationContext Operation(string operation = "demo-facts/ingest") =>
        new(AuditEntryPoints.Message,
            operation,
            new AuditActorContext("machine-1", "fact-consumer"),
            traceId: "fbe13a8493c655cdaa63f19080c322ed",
            correlationId: "corr-7");

    private static (AuditScope Scope, RecordingSink Sink, AuditOperationExecutor Executor) Create(
        AuditOperationExecutorOptions? options = null,
        bool enabled = true)
    {
        var scope = new AuditScope(new AuditChangeCollector(), new AuditScopeOptions { Enabled = enabled });
        var sink = new RecordingSink();
        return (scope, sink, new AuditOperationExecutor(scope, sink, options));
    }

    [Fact]
    public async Task SuccessWritesNonHttpOperationMetadata()
    {
        var (scope, sink, executor) = Create();

        var result = await executor.ExecuteAsync(Operation(), _ =>
        {
            scope.SetBusiness(category: "facts", action: "ingested", targetType: "settlement", targetId: "42");
            return Task.FromResult(42);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(42, result);
        var snapshot = Assert.Single(sink.Snapshots);
        Assert.True(snapshot.Success);
        Assert.Equal(0, snapshot.StatusCode);
        Assert.Null(snapshot.Request.HttpMethod);
        Assert.Null(snapshot.Request.RequestPath);
        Assert.Equal(AuditEntryPoints.Message, snapshot.Request.EntryPoint);
        Assert.Equal("demo-facts/ingest", snapshot.Request.OperationName);
        Assert.Equal("corr-7", snapshot.Request.CorrelationId);
        Assert.Equal("fbe13a8493c655cdaa63f19080c322ed", snapshot.Request.TraceId);
        Assert.Equal("machine-1", snapshot.Request.Actor?.SubjectId);
        Assert.Equal("facts", snapshot.Business.Category);
    }

    [Fact]
    public async Task EmptySuccessfulOperationStillWritesOperationEvidenceByDefault()
    {
        var (_, sink, executor) = Create();

        await executor.ExecuteAsync(Operation(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.True(snapshot.Success);
        Assert.Equal(AuditEntryPoints.Message, snapshot.Request.EntryPoint);
        Assert.Equal("demo-facts/ingest", snapshot.Request.OperationName);
        Assert.Equal("corr-7", snapshot.Request.CorrelationId);
        Assert.Null(snapshot.Business.Category);
        Assert.Null(snapshot.Business.Action);
    }

    [Fact]
    public async Task EmptySuccessfulOperationCanOptBackIntoEvidenceSuppression()
    {
        var (_, sink, executor) = Create(new AuditOperationExecutorOptions
        {
            AlwaysEmitOperationAudit = false
        });

        await executor.ExecuteAsync(Operation(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        Assert.Empty(sink.Snapshots);
    }

    [Fact]
    public async Task BodyExceptionWithoutBusinessEvidenceStillWritesFailureSnapshot()
    {
        var (_, sink, executor) = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(
            Operation(),
            _ => throw new InvalidOperationException("business failed"),
            TestContext.Current.CancellationToken));

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.False(snapshot.Success);
        Assert.Equal("OperationFailed", snapshot.FailureCode);
        Assert.Null(snapshot.Business.Category);
        Assert.Null(snapshot.Business.Action);
    }

    [Fact]
    public async Task BodyExceptionWritesFailureSnapshotAndPreservesOriginalException()
    {
        var (scope, sink, executor) = Create();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(Operation(), _ =>
        {
            scope.SetBusiness(action: "ingest");
            throw new InvalidOperationException("business failed");
        }, TestContext.Current.CancellationToken));

        Assert.Equal("business failed", error.Message);
        var snapshot = Assert.Single(sink.Snapshots);
        Assert.False(snapshot.Success);
        Assert.Equal("OperationFailed", snapshot.FailureCode);
        Assert.Equal(0, snapshot.StatusCode);
    }

    [Fact]
    public async Task CancellationIsRecordedAsCanceledFailure()
    {
        var (scope, sink, executor) = Create();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(Operation(), token =>
        {
            scope.SetBusiness(action: "ingest");
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cancellation.Token));

        var snapshot = Assert.Single(sink.Snapshots);
        Assert.False(snapshot.Success);
        Assert.Equal("OperationCanceled", snapshot.FailureCode);
    }

    [Fact]
    public async Task BestEffortSinkFailureDoesNotReplaceBusinessResult()
    {
        var (scope, sink, executor) = Create();
        sink.ThrowOnWrite = true;

        var result = await executor.ExecuteAsync(Operation(), _ =>
        {
            scope.SetBusiness(action: "ingest");
            return Task.FromResult(7);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(7, result);
        Assert.True(sink.WriteAttempted);
    }

    [Fact]
    public async Task StrictSinkFailureCanReplaceOnlySuccessfulBusinessOutcome()
    {
        var (scope, sink, executor) = Create(new AuditOperationExecutorOptions
        {
            SinkFailureMode = AuditSinkFailureMode.FailOperation
        });
        sink.ThrowOnWrite = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(
            Operation(), _ =>
            {
                scope.SetBusiness(action: "ingest");
                return Task.FromResult(7);
            }, TestContext.Current.CancellationToken));
        Assert.True(sink.WriteAttempted);
    }

    [Fact]
    public async Task StrictSinkFailureDoesNotMaskTheOriginalBusinessFailure()
    {
        var (scope, sink, executor) = Create(new AuditOperationExecutorOptions
        {
            SinkFailureMode = AuditSinkFailureMode.FailOperation
        });
        sink.ThrowOnWrite = true;

        var error = await Assert.ThrowsAsync<ApplicationException>(() => executor.ExecuteAsync(Operation(), _ =>
        {
            scope.SetBusiness(action: "ingest");
            throw new ApplicationException("original");
        }, TestContext.Current.CancellationToken));

        Assert.Equal("original", error.Message);
    }

    [Fact]
    public async Task InitializationConflictFailsBeforeBodyRuns()
    {
        var (scope, sink, executor) = Create();
        scope.Initialize(new AuditRequestContext(DateTimeOffset.UtcNow, "JOB", "legacy/job"));
        var bodyRan = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(Operation(), _ =>
        {
            bodyRan = true;
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken));

        Assert.False(bodyRan);
        Assert.Empty(sink.Snapshots);
    }

    [Fact]
    public async Task DisabledAuditStillExecutesBodyWithoutAuditRow()
    {
        var (scope, sink, executor) = Create(enabled: false);

        var result = await executor.ExecuteAsync(Operation(), _ =>
        {
            scope.SetBusiness(action: "ingest");
            scope.MarkFailure("ignored");
            return Task.FromResult(3);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(3, result);
        Assert.Empty(sink.Snapshots);
    }

    [Fact]
    public void OperationContextRejectsUnboundedOrControlMetadata()
    {
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("", "operation"));
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("message", new string('x', 257)));
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("message\n", "operation"));
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("message", "operation", traceId: "not-a-w3c-trace-id"));
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("message", "operation", traceId: new string('0', 32)));
        Assert.Throws<ArgumentException>(() => new AuditOperationContext("message", "operation", correlationId: new string('x', 129)));
    }

    [Fact]
    public async Task RegistrationResolvesScopedExecutor()
    {
        var services = new ServiceCollection()
            .AddScoped<IAuditScope>(_ => new AuditScope(new AuditChangeCollector(), new AuditScopeOptions()))
            .AddSingleton<IAuditSnapshotSink>(new RecordingSink())
            .AddPubSoftAuditOperationExecutor()
            .BuildServiceProvider();

        await using var scope = services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<AuditOperationExecutor>();
        await executor.ExecuteAsync(Operation(), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EfSinkPersistsOperationMetadataAndQueryFiltersMatch()
    {
        await using var context = Ctx.Create(out var options);
        var serviceProvider = new ServiceCollection().BuildServiceProvider();
        var sink = new EfCoreAuditSnapshotSink<Ctx>(options, new TestIdGenerator(), serviceProvider);
        var snapshot = new AuditRequestSnapshot(
            new AuditRequestContext(DateTimeOffset.UtcNow, null, null,
                Actor: new AuditActorContext("machine-1", "consumer"),
                TraceId: "fbe13a8493c655cdaa63f19080c322ed")
            {
                EntryPoint = AuditEntryPoints.Message,
                OperationName = "facts/ingest",
                CorrelationId = "corr-1"
            },
            new AuditBusinessContext("facts", "ingested"),
            Success: true,
            StatusCode: 0,
            FailureCode: null,
            Duration: TimeSpan.FromMilliseconds(3),
            Changes: []);
        await sink.WriteAsync(snapshot, TestContext.Current.CancellationToken);

        var row = Assert.Single(context.Set<AuditLogRecord>());
        Assert.Equal(AuditEntryPoints.Message, row.EntryPoint);
        Assert.Equal("facts/ingest", row.OperationName);
        Assert.Equal("corr-1", row.CorrelationId);

        var query = new AuditLogQueryService<Ctx>(context);
        var hit = await query.GetListAsync(new AuditLogQueryFilter
        {
            EntryPoint = AuditEntryPoints.Message,
            OperationName = "facts/ingest",
            CorrelationId = "corr-1",
            IncludeAllTenants = true
        }, TestContext.Current.CancellationToken);
        Assert.Single(hit.Items);

        var miss = await query.GetListAsync(new AuditLogQueryFilter
        {
            EntryPoint = AuditEntryPoints.Job,
            IncludeAllTenants = true
        }, TestContext.Current.CancellationToken);
        Assert.Empty(miss.Items);
    }

    private sealed class RecordingSink : IAuditSnapshotSink
    {
        public List<AuditRequestSnapshot> Snapshots { get; } = [];
        public bool ThrowOnWrite { get; set; }
        public bool WriteAttempted { get; private set; }
        public ValueTask WriteAsync(AuditRequestSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            WriteAttempted = true;
            if (ThrowOnWrite)
                throw new InvalidOperationException("sink unavailable");
            Snapshots.Add(snapshot);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestIdGenerator : IIdGenerator
    {
        public long NextId() => PubSoft.Testing.TestIds.Next();
    }

    private sealed class Tenant : PubSoft.Domain.ITenantContext
    {
        public long? TenantId => null;
    }

    private sealed class Ctx(DbContextOptions<Ctx> options) : PubSoftDbContext(options, new Tenant())
    {
        public static Ctx Create(out DbContextOptions<Ctx> options)
        {
            options = new DbContextOptionsBuilder<Ctx>()
                .UseSqlite($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared")
                .Options;
            var context = new Ctx(options);
            context.Database.OpenConnection();
            context.Database.EnsureCreated();
            return context;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftAuditPersistence();
        }
    }
}
