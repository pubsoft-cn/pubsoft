using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PubSoft.AspNetCore;
using PubSoft.AspNetCore.Authentication;
using PubSoft.AspNetCore.Authorization;
using PubSoft.Authorization;
using Xunit;

namespace PubSoft.Core.Tests;

/// <summary>
/// Regression tests for the audit-options dual-path trap and the permission-chain
/// lazy-resolution trap: both used to surface late or silently, both must now be
/// correct by construction or fail loud at startup.
/// </summary>
public sealed class FrameworkDebtGuardTests
{
    [Fact]
    public async Task ParameterlessExplicitMountInheritsConfiguredAuditOptions()
    {
        // Regression: AddPubSoftAudit(o => capture on) followed by a parameterless
        // UsePubSoftAudit() used to mount with all-default options, silently discarding
        // the configured capture flags. The explicit mount must inherit them now.
        var sink = new CountingAuditSink();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddPubSoftAudit(o => o.CaptureActor = true);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditScope, CountingAuditScope>();
        builder.Services.AddScoped<PubSoft.Auditing.IAuditSnapshotSink>(_ => sink);
        builder.Services.AddScoped<PubSoft.Auditing.IAuditActorAccessor, ItemAuditActorAccessor>();
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Items["actor"] = new PubSoft.Auditing.AuditActorContext("subject-7", "inheritance-probe");
            return next(context);
        });
        app.UsePubSoftAudit();
        app.MapGet("/", () => "ok");
        await app.StartAsync(TestContext.Current.CancellationToken);

        var response = await app.GetTestClient().GetAsync("/", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        Assert.Equal(1, sink.Writes);
        Assert.Equal("subject-7", sink.LastSnapshot?.Request.Actor?.SubjectId);
    }

    [Fact]
    public async Task PermissionChainValidatorThrowsWithoutSubjectAccessor()
    {
        var services = new ServiceCollection();
        services.AddPubSoftPermissionAuthorization();
        await using var provider = services.BuildServiceProvider();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunStartupValidators(provider));
        Assert.Contains("AddAuthenticatedSubjectAccessor", ex.Message);
        Assert.Contains("not substitutes", ex.Message);
    }

    [Fact]
    public async Task PermissionChainValidatorPassesWithFullChain()
    {
        var services = new ServiceCollection();
        services.AddPubSoftPermissionAuthorization();
        services.AddAuthenticatedSubjectAccessor("sub", "test-issuer");
        services.AddPubSoftTenantContext();
        services.AddSingleton(new PermissionDefinitionRegistry([]));
        services.AddSingleton<IPermissionGrantProvider>(new EmptyGrantProvider());
        services.AddHttpContextAccessor();
        await using var provider = services.BuildServiceProvider();

        await RunStartupValidators(provider);
    }

    private static async Task RunStartupValidators(ServiceProvider provider)
    {
        foreach (var hosted in provider.GetRequiredService<IEnumerable<IHostedService>>())
            await hosted.StartAsync(TestContext.Current.CancellationToken);
    }

    private sealed class EmptyGrantProvider : IPermissionGrantProvider
    {
        public Task<IReadOnlyList<PermissionGrant>> GetGrantsAsync(
            long subjectId, long? tenantId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<PermissionGrant>>([]);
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
}
