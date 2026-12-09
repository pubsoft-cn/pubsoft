using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PubSoft.AspNetCore;
using PubSoft.Domain;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Silent-degradation family: a feature must not no-op silently when the host forgets one
/// half of the Add/Use pair. Add* now auto-mounts its middleware via IStartupFilter, and
/// explicit Use* calls warn at registration when the services are missing.
/// </summary>
public sealed class PipelineAutoMountTests
{
    [Fact]
    public async Task AddOnly_AutoMountsSaveChanges_SaveRunsOnRequest()
    {
        var participant = new CountingParticipant();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftRequestSaveChanges();
        builder.Services.AddSingleton<IPubSoftSaveParticipant>(participant);
        // Deliberately no UsePubSoftRequestSaveChanges - the forgotten half.
        await using var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, participant.Calls);
    }

    [Fact]
    public async Task AddAndUse_DoubleMount_SaveStillRunsOnce()
    {
        var participant = new CountingParticipant();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftRequestSaveChanges();
        builder.Services.AddSingleton<IPubSoftSaveParticipant>(participant);
        await using var app = builder.Build();
        // Explicit mount on top of the auto-mount - ordering opt-in must not double-save.
        app.UsePubSoftRequestSaveChanges();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, participant.Calls);
    }

    [Fact]
    public void UseOnly_WarnsWhenSaveChangesServiceMissing()
    {
        // Same fail-loud shape as the audit check: middleware mounted without the service
        // must say so at registration time instead of passing requests through silently.
        var logger = new ListLoggerFactory();
        var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(logger)
            .BuildServiceProvider();
        var app = new ApplicationBuilder(services);

        app.UsePubSoftRequestSaveChanges();

        Assert.Contains(logger.Warnings, w => w.Contains(nameof(PubSoftRequestSaveChanges)));
    }

    [Fact]
    public async Task AddPubSoftAudit_AutoMounts_SinkReceivesRow()
    {
        var scope = new CountingAuditScope();
        var sink = new CountingAuditSink();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftAudit(o => o.CaptureActor = true);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditScope>(_ => scope);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditSnapshotSink>(_ => sink);
        await using var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, sink.Writes);
    }


    [Fact]
    public async Task AddPubSoftAudit_HeadAutoMount_CapturesLateClientIpAndActor()
    {
        var sink = new CountingAuditSink();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddPubSoftAudit(options =>
        {
            options.CaptureClientIp = true;
            options.CaptureActor = true;
        });
        builder.Services.AddScoped<PubSoft.Auditing.IAuditScope, CountingAuditScope>();
        builder.Services.AddScoped<PubSoft.Auditing.IAuditSnapshotSink>(_ => sink);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditActorAccessor, ItemAuditActorAccessor>();
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.42");
            context.Items["actor"] = new PubSoft.Auditing.AuditActorContext("subject-42", "late-user");
            return next(context);
        });
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, sink.Writes);
        Assert.Equal("198.51.100.42", sink.LastSnapshot?.Request.ClientIp);
        Assert.Equal("subject-42", sink.LastSnapshot?.Request.Actor?.SubjectId);
    }

    [Fact]
    public async Task AddPubSoftAudit_AndUse_WritesSingleRow()
    {
        var scope = new CountingAuditScope();
        var sink = new CountingAuditSink();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftAudit(o => o.CaptureActor = true);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditScope>(_ => scope);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditSnapshotSink>(_ => sink);
        await using var app = builder.Build();
        app.UsePubSoftAudit(new AuditMiddlewareOptions { CaptureActor = true });
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, sink.Writes);
    }

    [Fact]
    public async Task AddPubSoftAudit_AndUse_ExplicitOptionsWin()
    {
        // Regression: the auto-mounted instance used to run first at the pipeline head with the
        // Add-time options, so the explicit mount was skipped as a duplicate and its capture
        // flags never applied. The explicit mount must win instead.
        var scope = new CountingAuditScope();
        var sink = new CountingAuditSink();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftAudit(); // auto-mount with all capture flags off
        builder.Services.AddScoped<PubSoft.Auditing.IAuditScope>(_ => scope);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditSnapshotSink>(_ => sink);
        await using var app = builder.Build();
        app.UsePubSoftAudit(new AuditMiddlewareOptions { CaptureUserAgent = true });
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var client = app.GetTestClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("explicit-probe");
        var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, sink.Writes);
        Assert.Equal("explicit-probe", scope.LastRequest?.UserAgent);
    }

    [Fact]
    public async Task AddAndUse_ShortCircuitAboveExplicitMount_SaveDoesNotRun()
    {
        // The explicit mount position must govern: a middleware registered above it that
        // short-circuits the request keeps the save-changes boundary out of scope. Pre-fix the
        // auto-mounted head instance would still have saved.
        var participant = new CountingParticipant();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddPubSoftRequestSaveChanges();
        builder.Services.AddSingleton<IPubSoftSaveParticipant>(participant);
        await using var app = builder.Build();
        app.Use((context, next) =>
            context.Request.Path == "/short"
                ? Task.CompletedTask
                : next(context));
        app.UsePubSoftRequestSaveChanges();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var shortResponse = await app.GetTestClient().GetAsync("/short", TestContext.Current.CancellationToken);
        Assert.Equal(0, participant.Calls);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        Assert.Equal(1, participant.Calls);
    }

    [Fact]
    public void AddPubSoftAudit_Twice_RegistersSingleStartupFilter()
    {
        var services = new ServiceCollection();
        services.AddPubSoftAudit();
        services.AddPubSoftAudit();

        Assert.Single(services, d => d.ServiceType == typeof(IStartupFilter));
    }

    private sealed class CountingParticipant : IPubSoftSaveParticipant
    {
        public int Calls;
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(0);
        }
    }

    private sealed class CountingAuditScope : PubSoft.Auditing.IAuditScope
    {
        public bool IsEnabled => true;
        public bool IsFinalizing => false;
        public PubSoft.Auditing.AuditRequestContext? LastRequest;
        public void Initialize(PubSoft.Auditing.AuditRequestContext request) => LastRequest = request;
        public void SetBusiness(
            string? category = null, string? action = null, string? targetType = null,
            string? targetId = null, string? targetName = null, string? detail = null)
        { }
        public void MarkFailure(string? failureCode = null) { }
        public PubSoft.Auditing.AuditRequestSnapshot? Finalize(bool success, int statusCode)
            => new(
                LastRequest ?? new PubSoft.Auditing.AuditRequestContext(DateTimeOffset.UtcNow, "GET", "/"),
                new PubSoft.Auditing.AuditBusinessContext(),
                success,
                statusCode,
                null,
                TimeSpan.Zero,
                []);
    }

    private sealed class ItemAuditActorAccessor(Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor)
        : PubSoft.Auditing.IAuditActorAccessor
    {
        public PubSoft.Auditing.AuditActorContext? GetCurrentActor()
            => httpContextAccessor.HttpContext?.Items["actor"] as PubSoft.Auditing.AuditActorContext;
    }

    private sealed class CountingAuditSink : PubSoft.Auditing.IAuditSnapshotSink
    {
        public int Writes;
        public PubSoft.Auditing.AuditRequestSnapshot? LastSnapshot;
        public ValueTask WriteAsync(PubSoft.Auditing.AuditRequestSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Writes);
            LastSnapshot = snapshot;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ListLoggerFactory : ILoggerFactory
    {
        public List<string> Warnings { get; } = [];
        public void AddProvider(ILoggerProvider provider) { }
        public ILogger CreateLogger(string categoryName) => new ListLogger(Warnings);
        public void Dispose() { }
    }

    private sealed class ListLogger(List<string> warnings) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                warnings.Add(formatter(state, exception));
        }
    }
}
