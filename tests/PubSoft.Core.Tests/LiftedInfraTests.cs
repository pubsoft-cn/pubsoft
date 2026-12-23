using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PubSoft.AspNetCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class LiftedInfraTests
{
    [Fact]
    public async Task GlobalExceptionHandler_MapsDomainExceptionTo400()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        var handled = await handler.TryHandleAsync(ctx, new DomainException("bad state"), TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(400, ctx.Response.StatusCode);
        ctx.Response.Body.Position = 0;
        var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"code\":400", body);
        Assert.Contains("bad state", body);
        Assert.Contains("traceId", body);
    }

    [Fact]
    public async Task GlobalExceptionHandler_DomainExceptionDeclaredStatusCodeWins()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await handler.TryHandleAsync(ctx, new DomainException("conflict") { StatusCode = 409 }, TestContext.Current.CancellationToken);

        Assert.Equal(409, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task GlobalExceptionHandler_DomainExceptionMachineCodeEmittedWhenPresent()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await handler.TryHandleAsync(ctx, new DomainException("taken") { Code = "slot_taken" }, TestContext.Current.CancellationToken);

        ctx.Response.Body.Position = 0;
        var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"errorCode\":\"slot_taken\"", body);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ErrorCodeFieldOmittedForNonDomainExceptions()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await handler.TryHandleAsync(ctx, new Exception("boom"), TestContext.Current.CancellationToken);

        ctx.Response.Body.Position = 0;
        var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("errorCode", body);
    }

    [Fact]
    public async Task GlobalExceptionHandler_CustomMappingWinsOverDefaults()
    {
        var options = new GlobalExceptionHandlerOptions();
        options.CustomMappings[typeof(IOException)] = 503;
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, options);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await handler.TryHandleAsync(ctx, new IOException("io"), TestContext.Current.CancellationToken);

        Assert.Equal(503, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task GlobalExceptionHandler_UnknownExceptionYields500()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await handler.TryHandleAsync(ctx, new Exception("boom"), TestContext.Current.CancellationToken);

        Assert.Equal(500, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task SecurityExceptionDetailsAreNotDisclosed()
    {
        var options = new GlobalExceptionHandlerOptions();
        options.CustomMappings[typeof(IOException)] = 503;
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, options);

        var argument = await InvokeAndReadBodyAsync(handler, new ArgumentException("secret input value: private-token"));
        Assert.Equal(400, argument.StatusCode);
        Assert.DoesNotContain("private-token", argument.Body);
        Assert.Contains("invalid request", argument.Body);

        var invalidOperation = await InvokeAndReadBodyAsync(handler, new InvalidOperationException("connection string password=private-token"));
        Assert.Equal(400, invalidOperation.StatusCode);
        Assert.DoesNotContain("private-token", invalidOperation.Body);
        Assert.Contains("invalid request", invalidOperation.Body);

        var keyNotFound = await InvokeAndReadBodyAsync(handler, new KeyNotFoundException("secret row private-token"));
        Assert.Equal(404, keyNotFound.StatusCode);
        Assert.DoesNotContain("private-token", keyNotFound.Body);
        Assert.Contains("not found", keyNotFound.Body);

        var customMapped = await InvokeAndReadBodyAsync(handler, new IOException("failed to read /etc/private-token"));
        Assert.Equal(503, customMapped.StatusCode);
        Assert.DoesNotContain("private-token", customMapped.Body);
        Assert.Contains("server error", customMapped.Body);

        var domain = await InvokeAndReadBodyAsync(handler, new DomainException("safe user-facing conflict"));
        Assert.Contains("safe user-facing conflict", domain.Body);
    }

    private static async Task<(int StatusCode, string Body)> InvokeAndReadBodyAsync(
        GlobalExceptionHandler handler, Exception exception)
    {
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();
        var handled = await handler.TryHandleAsync(ctx, exception, TestContext.Current.CancellationToken);
        Assert.True(handled);
        ctx.Response.Body.Position = 0;
        var body = await new StreamReader(ctx.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        return (ctx.Response.StatusCode, body);
    }

    [Fact]
    public async Task DbFirstConfigProvider_FallbackHitsWhenDbEmpty_ThenCaches()
    {
        var services = new ServiceCollection();
        services.AddScoped<IRepository<CfgRow, long>, EmptyRepo>();
        var provider = services.BuildServiceProvider();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var p = new TestConfigProvider(provider, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cfg:Items:0:Key"] = "k1",
                ["Cfg:Items:0:Val"] = "fallback-value",
            })
            .Build(), cache);

        var result = await p.GetConfigAsync("k1", TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("fallback-value", result!.Val);

        var cached = await p.GetConfigAsync("k1", TestContext.Current.CancellationToken);
        Assert.Equal("fallback-value", cached!.Val);
    }

    [Fact]
    public async Task DbFirstConfigProvider_MissReturnsNull()
    {
        var services = new ServiceCollection();
        services.AddScoped<IRepository<CfgRow, long>, EmptyRepo>();
        var provider = services.BuildServiceProvider();
        var p = new TestConfigProvider(provider, new ConfigurationBuilder().Build(),
            new MemoryCache(new MemoryCacheOptions()));

        Assert.Null(await p.GetConfigAsync("nope", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void InvalidateCache_RemovesEntry()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var p = new TestConfigProvider(new ServiceCollection().BuildServiceProvider(),
            new ConfigurationBuilder().Build(), cache);
        cache.Set("pfx_x", new CfgInfo { Key = "x" });

        p.InvalidateCache("x");

        Assert.False(cache.TryGetValue("pfx_x", out _));
    }

    private sealed class CfgRow { public long Id { get; set; } public string Key { get; set; } = ""; public string Val { get; set; } = ""; }
    private sealed class CfgInfo { public string Key { get; set; } = ""; public string Val { get; set; } = ""; }

    private sealed class EmptyRepo : IRepository<CfgRow, long>
    {
        public Task<IQueryable<CfgRow>> GetQueryableAsync() => Task.FromResult(Enumerable.Empty<CfgRow>().AsQueryable());
        public Task<CfgRow> GetAsync(long id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CfgRow?> FindAsync(long id, CancellationToken ct = default) => Task.FromResult<CfgRow?>(null);
        public Task<CfgRow> InsertAsync(CfgRow e, bool s = false, CancellationToken ct = default) => Task.FromResult(e);
        public Task<CfgRow> UpdateAsync(CfgRow e, bool s = false, CancellationToken ct = default) => Task.FromResult(e);
        public Task DeleteAsync(long id, bool s = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(CfgRow e, bool s = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateManyAsync(IEnumerable<CfgRow> es, bool s = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task InsertManyAsync(IEnumerable<CfgRow> es, bool s = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestConfigProvider : DbFirstConfigProvider<CfgRow, CfgInfo>
    {
        public TestConfigProvider(IServiceProvider sp, IConfiguration c, IMemoryCache m)
            : base(sp, c, m, NullLogger<TestConfigProvider>.Instance) { }
        protected override string CachePrefix => "pfx_";
        protected override string FallbackSectionName => "Cfg:Items";
        protected override string ConfigKey(CfgInfo info) => info.Key;
        protected override System.Linq.Expressions.Expression<Func<CfgRow, bool>> DbPredicate(string key) => r => r.Key == key;
        protected override CfgInfo ToInfo(CfgRow entity) => new() { Key = entity.Key, Val = entity.Val };
    }
}
