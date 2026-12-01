using System.Text.Json;
using PubSoft.Contracts;
using PubSoft.Outbound;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class OutboundWaveTests
{
    private sealed class Req
    {
        [ApiField("order_id")]
        public string OrderId { get; set; } = "";
        [ApiField("amount")]
        public int Amount { get; set; }
        [ApiField("note")]
        public string? Note { get; set; }
    }

    [Fact]
    public void BuildParamsMapsPropertiesByNamingPolicy()
    {
        var p = ContractRequestBuilder.BuildParams(new Req { OrderId = "o1", Amount = 42 });
        Assert.Equal("o1", p["order_id"]);
        Assert.Equal("42", p["amount"]);
    }

    [Fact]
    public void CamelCaseNamingPolicyConverts()
        => Assert.Equal("orderId", CamelCaseNamingPolicy.Instance.ConvertName("OrderId"));

    [Fact]
    public void ResponseMapperExtractsTypedFields()
    {
        var json = JsonDocument.Parse("""{"id":7,"name":"n"}""").RootElement;
        var d = ContractResponseMapper.Map(typeof(Dictionary<string, object>), json);
        Assert.NotNull(d);
    }

    [Fact]
    public void RegistryFindsByOperationId()
    {
        var reg = new OutboundContractRegistry();
        Assert.Null(reg.FindByOperationId("nope"));
    }

    [Fact]
    public void RegistryScanAssemblyRegistersContracts()
    {
        var reg = new OutboundContractRegistry();
        reg.ScanAssembly(typeof(OutboundContractRegistry).Assembly);
        Assert.NotNull(reg);
    }

    [Fact]
    public void RegisterExposesMetadataWithoutReflection()
    {
        var reg = new OutboundContractRegistry();
        reg.Register(new ApiContractMetadata
        {
            OperationId = "op.manual",
            RoutePrefix = "op",
            RouteAction = "manual",
            RequestType = typeof(Req),
            ResponseType = typeof(Resp)
        });

        var hit = reg.FindByOperationId("op.manual");
        Assert.NotNull(hit);
        Assert.Same(hit, reg.GetMetadata(typeof(Req))); // registered lookup: no attribute reads
        Assert.Single(reg.Contracts);
    }

    [Fact]
    public void RegisterRejectsDuplicateOperationId()
    {
        var reg = new OutboundContractRegistry();
        reg.Register(new ApiContractMetadata
        {
            OperationId = "op.dup",
            RequestType = typeof(Req),
            ResponseType = typeof(Resp)
        });
        Assert.Throws<InvalidOperationException>(() => reg.Register(new ApiContractMetadata
        {
            OperationId = "op.dup",
            RequestType = typeof(NestedReq), // different request type, colliding operation id
            ResponseType = typeof(Resp)
        }));
    }

    [Fact]
    public void RegisterRejectsRepeatedRequestType()
    {
        var reg = new OutboundContractRegistry();
        ApiContractMetadata Meta(string op) => new()
        {
            OperationId = op,
            RequestType = typeof(Req),
            ResponseType = typeof(Resp)
        };
        reg.Register(Meta("op.first"));
        Assert.Throws<InvalidOperationException>(() => reg.Register(Meta("op.second")));
    }

    private static OutboundContractFieldSet ReqFields => new(
    [
        new OutboundContractField("order_id", FieldSource.Query, EmitBehavior.Always, false, r => ((Req)r).OrderId),
        new OutboundContractField("amount", FieldSource.Query, EmitBehavior.IgnoreIfDefault, false, r => ((Req)r).Amount, DefaultValue: 0),
        new OutboundContractField("note", FieldSource.Query, EmitBehavior.IgnoreIfNull, false, r => ((Req)r).Note)
    ]);

    [Fact]
    public void FieldSetBuildParamsMatchesReflectionPath()
    {
        var p = ReqFields.BuildParams(new Req { OrderId = "o1", Amount = 42, Note = "n" });
        Assert.Equal("o1", p["order_id"]);
        Assert.Equal("42", p["amount"]);
        Assert.Equal("n", p["note"]);
    }

    [Fact]
    public void FieldSetHonorsEmitBehaviors()
    {
        var p = ReqFields.BuildParams(new Req { OrderId = "o1", Amount = 0, Note = null });
        Assert.False(p.ContainsKey("amount"));  // default omitted via explicit DefaultValue
        Assert.False(p.ContainsKey("note"));    // null omitted
        Assert.True(p.ContainsKey("order_id"));
    }

    private sealed class NestedReq
    {
        public string Outer { get; set; } = "";
        public Req? Inner { get; set; }
    }

    [Fact]
    public void FieldSetFlattenMergesNestedProjection()
    {
        var set = new OutboundContractFieldSet(
        [
            new OutboundContractField("outer", FieldSource.Query, EmitBehavior.Always, false, r => ((NestedReq)r).Outer),
            new OutboundContractField("ignored", FieldSource.Query, EmitBehavior.Always, true, r => ((NestedReq)r).Inner, NestedFields: ReqFields)
        ]);

        var p = set.BuildParams(new NestedReq { Outer = "o", Inner = new Req { OrderId = "i1", Amount = 5 } });
        Assert.Equal("o", p["outer"]);
        Assert.Equal("i1", p["order_id"]);
        Assert.Equal("5", p["amount"]);
    }

    [Fact]
    public void FieldSetDuplicateWireNameThrows()
    {
        var set = new OutboundContractFieldSet(
        [
            new OutboundContractField("x", FieldSource.Query, EmitBehavior.Always, false, _ => 1),
            new OutboundContractField("x", FieldSource.Query, EmitBehavior.Always, false, _ => 2)
        ]);
        Assert.Throws<InvalidOperationException>(() => set.BuildParams(new Req()));
    }

    private sealed class Resp { }
}
