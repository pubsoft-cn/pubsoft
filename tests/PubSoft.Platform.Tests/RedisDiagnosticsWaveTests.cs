using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PubSoft.Caching.Redis;
using PubSoft.Monitoring;
using StackExchange.Redis;
using Xunit;

namespace PubSoft.Platform.Tests;

/// <summary>Redis connection posture diagnostics coverage.</summary>
public sealed class RedisDiagnosticsWaveTests
{
    private const string RedisEnv = "PUBSOFT_REDIS";
    private static string? RedisConn => System.Environment.GetEnvironmentVariable(RedisEnv);

    [Fact]
    public void UnregisteredMultiplexerWarns()
    {
        var sp = new ServiceCollection().BuildServiceProvider();
        var entries = new RedisConnectionStartupDiagnostics(sp).Collect().ToList();
        var entry = Assert.Single(entries);
        Assert.Equal(StartupDiagnosticsStatus.Warning, entry.Status);
        Assert.Contains("IConnectionMultiplexer", entry.Detail);
    }

    [Fact]
    public async Task RegisteredMultiplexerReportsOk()
    {
        if (RedisConn is null) return; // needs PUBSOFT_REDIS
        await using var mux = await ConnectionMultiplexer.ConnectAsync(RedisConn);
        var sp = new ServiceCollection().AddSingleton<IConnectionMultiplexer>(mux).BuildServiceProvider();
        var entries = new RedisConnectionStartupDiagnostics(sp).Collect().ToList();
        Assert.NotEmpty(entries);
        Assert.DoesNotContain(entries, e => e.Status == StartupDiagnosticsStatus.Error);
    }

    [Fact]
    public async Task RedisHealthCheckHonorsCancellationWhilePingIsPending()
    {
        var ping = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var database = DispatchProxy.Create<IDatabase, UnusedDatabaseProxy>();
        ((UnusedDatabaseProxy)database).PingTask = ping.Task;
        var multiplexer = DispatchProxy.Create<IConnectionMultiplexer, UnusedMultiplexerProxy>();
        ((UnusedMultiplexerProxy)multiplexer).Database = database;
        using var cancellation = new CancellationTokenSource();

        var check = new RedisHealthCheck(multiplexer);
        var pending = check.CheckHealthAsync(new HealthCheckContext(), cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private class UnusedDatabaseProxy : DispatchProxy
    {
        public Task<TimeSpan> PingTask { get; set; } = Task.FromResult(TimeSpan.Zero);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IDatabase.PingAsync)
                ? PingTask
                : throw new InvalidOperationException("Unexpected Redis database operation.");
    }

    private class UnusedMultiplexerProxy : DispatchProxy
    {
        public IDatabase Database { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IConnectionMultiplexer.GetDatabase)
                ? Database
                : throw new InvalidOperationException("Unexpected Redis multiplexer operation.");
    }
}
