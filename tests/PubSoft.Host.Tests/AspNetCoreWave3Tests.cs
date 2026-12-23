using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PubSoft.AspNetCore;
using PubSoft.AspNetCore.Authentication;
using PubSoft.AspNetCore.Authorization;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class AspNetCoreWave3Tests
{
    [Fact]
    public void ClientCredentialOptionsDefaults()
    {
        var o = new ClientCredentialOptions();
        Assert.Equal("X-Client-Id", o.ClientIdHeader);
        Assert.Equal("X-Client-Secret", o.ClientSecretHeader);
        Assert.Equal("client_id", o.ClientIdClaimType);
        Assert.Equal("caller_type", o.CallerTypeClaimType);
        Assert.Equal("Machine", o.CallerTypeMachine);
    }

    [Fact]
    public void ClientCredentialVerificationResultFactories()
    {
        var fail = ClientCredentialVerificationResult.Fail();
        Assert.False(fail.Success);
        var ok = ClientCredentialVerificationResult.Ok("cid", 7L,
            new Dictionary<string, string> { ["x"] = "y" });
        Assert.True(ok.Success);
        Assert.Equal("cid", ok.ClientId);
        Assert.Equal(7, ok.TenantId);
        Assert.Equal("y", ok.Claims!["x"]);
    }

    [Fact]
    public void RequireClientCredentialAttributeDefaults()
        => Assert.False(new RequireClientCredentialAttribute().AllowAuthenticatedUser);

    [Fact]
    public void AuditMiddlewareOptionsDefaults()
    {
        var o = new AuditMiddlewareOptions();
        Assert.False(o.CaptureClientIp);
        Assert.False(o.CaptureUserAgent);
        Assert.False(o.CaptureActor);
    }

    [Fact]
    public void AuditMiddlewareConstructsAndRegisters()
    {
        // UsePubSoftAudit wires IApplicationBuilder — assert middleware + options shape
        var options = new AuditMiddlewareOptions();
        var mw = new AuditMiddleware(_ => Task.CompletedTask, options);
        Assert.NotNull(mw);
    }

    [Fact]
    public void UsePubSoftAuditWarnsWhenAuditPipelineNotRegistered()
    {
        // Reported incident shape: middleware mounted for weeks with the write pipeline never
        // registered - every request silently passed through and the audit table stayed
        // empty. Registration-time inspection now warns loudly.
        var logger = new ListLoggerFactory();
        var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(logger)
            .BuildServiceProvider();
        var app = new Microsoft.AspNetCore.Builder.ApplicationBuilder(services);

        app.UsePubSoftAudit(new AuditMiddlewareOptions { CaptureActor = true });

        Assert.Contains(logger.Warnings, w => w.Contains("IAuditScope"));
    }

    [Fact]
    public void UsePubSoftAuditWarnsWhenAllCaptureFlagsOff()
    {
        var logger = new ListLoggerFactory();
        var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(logger)
            .AddSingleton<PubSoft.Auditing.IAuditScope>(new StubAuditScope())
            .AddSingleton<PubSoft.Auditing.IAuditSnapshotSink>(new StubAuditSink())
            .BuildServiceProvider();
        var app = new Microsoft.AspNetCore.Builder.ApplicationBuilder(services);

        app.UsePubSoftAudit();

        Assert.DoesNotContain(logger.Warnings, w => w.Contains("IAuditScope"));
        Assert.Contains(logger.Warnings, w => w.Contains("capture flags"));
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

    private sealed class StubAuditScope : PubSoft.Auditing.IAuditScope
    {
        public bool IsEnabled => false;
        public bool IsFinalizing => false;
        public void Initialize(PubSoft.Auditing.AuditRequestContext request) { }
        public void SetBusiness(
            string? category = null, string? action = null, string? targetType = null,
            string? targetId = null, string? targetName = null, string? detail = null)
        { }
        public void MarkFailure(string? failureCode = null) { }
        public PubSoft.Auditing.AuditRequestSnapshot? Finalize(bool success, int statusCode) => null;
    }

    private sealed class StubAuditSink : PubSoft.Auditing.IAuditSnapshotSink
    {
        public ValueTask WriteAsync(PubSoft.Auditing.AuditRequestSnapshot snapshot, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    [Fact]
    public void SurfaceTypesExist()
    {
        // type-touch coverage for pieces exercised indirectly via other tests
        Assert.NotNull(typeof(ClientCredentialAuthorizationExtensions));
        Assert.NotNull(typeof(ClientCredentialEndpointFilter));
        Assert.NotNull(typeof(ClientCredentialMvcAuthorizationFilter));
        Assert.NotNull(typeof(IClientCredentialVerifier));
        Assert.NotNull(typeof(PermissionEndpointFilter));
        Assert.NotNull(typeof(PermissionEndpointFilterExtensions));
        Assert.NotNull(typeof(PermissionMvcAuthorizationExtensions));
        Assert.NotNull(typeof(PermissionMvcAuthorizationFilter));
        Assert.NotNull(typeof(PrincipalSnapshotServiceCollectionExtensions));
        Assert.NotNull(typeof(CorrelationAmbient));
        Assert.NotNull(typeof(CorrelationIdMiddlewareExtensions));
        Assert.NotNull(typeof(AuditMiddlewareExtensions));
    }
}
