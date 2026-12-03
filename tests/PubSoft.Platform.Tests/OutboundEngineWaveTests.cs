using PubSoft.Contracts;
using PubSoft.Outbound;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboundEngineWaveTests
{
    public sealed class Resp { public int Code { get; set; } }

    [ApiOperation("op.get")]
    public sealed class Req : IApiRequest<Resp>
    {
        [ApiField("id")] public int Id { get; set; }
    }

    private sealed class Provider(string name, string op, object result) : IOutboundProvider
    {
        public string ProviderName => name;
        public int Calls;
        public bool CanExecute(string operationId) => operationId == op;
        public Task<object> ExecuteAsync(string operationId, object request, OutboundProviderContext context, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private static OutboundEngine Engine(params IOutboundProvider[] ps)
        => new(ps, new OutboundContractRegistry());

    [Fact]
    public async Task ExecuteAsyncRoutesToMatchingProvider()
    {
        var p = new Provider("a", "op.get", new Resp { Code = 7 });
        var engine = Engine(p);
        var r = await engine.ExecuteAsync<Req, Resp>(new Req { Id = 1 }, "profile", 1L, TestContext.Current.CancellationToken);
        Assert.Equal(7, r.Code);
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task ExecuteAsyncThrowsWhenNoProvider()
    {
        var engine = Engine(new Provider("a", "op.other", new Resp()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteAsync<Req, Resp>(new Req(), "profile", 1L, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExecuteAsyncThrowsWhenAmbiguousProviders()
    {
        var engine = Engine(
            new Provider("a", "op.get", new Resp()),
            new Provider("b", "op.get", new Resp()));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteAsync<Req, Resp>(new Req(), "profile", 1L, TestContext.Current.CancellationToken));
        Assert.Contains("More than one", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsyncNormalizesAndValidates()
    {
        var p = new Provider("a", "op.norm", new Resp());
        var engine = Engine(p);
        var req = new NormReq { Value = "  hi  " };
        await engine.ExecuteAsync<NormReq, Resp>(req, "profile", 1L, TestContext.Current.CancellationToken);
        Assert.Equal("hi", req.Value);      // Normalize trimmed
        Assert.True(req.Normalized);
    }

    [ApiOperation("op.norm")]
    public sealed class NormReq : IApiRequest<Resp>, IContractNormalizer
    {
        public bool Normalized;
        [ApiField("v")] public string? Value { get; set; }
        public void Normalize() { Normalized = true; Value = Value?.Trim(); }
    }

    [Fact]
    public async Task ExecuteAsyncPrefersMetadataRequiredValidator()
    {
        var registry = new OutboundContractRegistry();
        registry.Register(new ApiContractMetadata
        {
            OperationId = "op.get",
            RoutePrefix = "op",
            RouteAction = "get",
            RequestType = typeof(Req),
            ResponseType = typeof(Resp),
            RequiredValidator = request => ((Req)request).Id == 0 ? "id required." : null
        });
        var p = new Provider("a", "op.get", new Resp { Code = 9 });
        var engine = new OutboundEngine([p], registry);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteAsync<Req, Resp>(new Req { Id = 0 }, "profile", 1L, TestContext.Current.CancellationToken));
        Assert.Equal("id required.", ex.Message);
        Assert.Equal(0, p.Calls);

        var ok = await engine.ExecuteAsync<Req, Resp>(new Req { Id = 3 }, "profile", 1L, TestContext.Current.CancellationToken);
        Assert.Equal(9, ok.Code);
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task ExecuteAsyncDoesNotRunReflectionFallbackAfterSuccessfulRequiredDelegate()
    {
        var registry = new OutboundContractRegistry();
        registry.Register(new ApiContractMetadata
        {
            OperationId = "op.required-delegate",
            RoutePrefix = "op",
            RouteAction = "required-delegate",
            RequestType = typeof(DelegateValidatedReq),
            ResponseType = typeof(Resp),
            RequiredValidator = _ => null
        });
        var provider = new Provider("a", "op.required-delegate", new Resp());
        var engine = new OutboundEngine([provider], registry);

        await engine.ExecuteAsync<DelegateValidatedReq, Resp>(
            new DelegateValidatedReq(), "profile", 1L, TestContext.Current.CancellationToken);

        Assert.Equal(1, provider.Calls);
    }

    [ApiOperation("op.required-delegate")]
    public sealed class DelegateValidatedReq : IApiRequest<Resp>
    {
        [ApiField("value", IsRequired = true)]
        public string? Value { get; set; }
    }
}
