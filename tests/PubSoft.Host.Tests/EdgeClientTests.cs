using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using PubSoft.Edge;
using Xunit;
using PubSoft.Edge.Client;

namespace PubSoft.Core.Tests;

public sealed partial class EdgeClientTests
{
    private sealed class StubHttp(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest;
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return handler(request);
        }
    }

    private static HttpResponseMessage JsonResponse(object body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public void BuildRequestHmacSignsCredentialAndNonce()
    {
        var client = new EdgeClient(new HttpClient(), "cid", "secret", EdgeAuthScheme.Hmac);
        var req = client.BuildRequest("user.get", new { id = 1 });
        Assert.Equal("cid", req.ClientId);
        Assert.Equal("user.get", req.Method);
        Assert.Equal(EdgeAuthScheme.Hmac, req.Scheme);
        Assert.False(string.IsNullOrEmpty(req.Credential));
        Assert.False(string.IsNullOrEmpty(req.Nonce));
        Assert.False(string.IsNullOrEmpty(req.RequestId));
        Assert.Equal(1, req.Params.GetProperty("id").GetInt32());
    }

    [Fact]
    public void BuildRequestSessionUsesSessionKeyWithoutNonce()
    {
        var client = new EdgeClient(new HttpClient(), "cid", "session-key-1");
        var req = client.BuildRequest("user.get", null);
        Assert.Equal(EdgeAuthScheme.Session, req.Scheme);
        Assert.Equal("session-key-1", req.Credential);
    }

    [Fact]
    public void BuildRequestNoneHasNoCredential()
    {
        var client = new EdgeClient(new HttpClient(), "cid", EdgeAuthScheme.None);
        var req = client.BuildRequest("ping", null);
        Assert.Equal(EdgeAuthScheme.None, req.Scheme);
        Assert.Equal(string.Empty, req.Credential);
    }

    [Theory]
    [InlineData(EdgeAuthScheme.Hmac, true)]
    [InlineData(EdgeAuthScheme.Md5, true)]
    [InlineData(EdgeAuthScheme.Session, false)]
    [InlineData(EdgeAuthScheme.None, false)]
    public void GetSignPayloadOnlyForSignedSchemes(EdgeAuthScheme scheme, bool expectPayload)
    {
        var client = scheme == EdgeAuthScheme.Session
            ? new EdgeClient(new HttpClient(), "cid", "sk")
            : new EdgeClient(new HttpClient(), "cid", "sk", scheme);
        Assert.Equal(expectPayload, client.GetSignPayload("m", null) is not null);
    }

    [Fact]
    public async Task InvokeAsyncDeserializesData()
    {
        var stub = new StubHttp(_ => JsonResponse(new
        {
            ok = true,
            code = "0",
            message = "",
            data = new { name = "n1" },
            requestId = "r1",
        }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret", EdgeAuthScheme.Hmac);
        var result = await client.InvokeAsync<Dictionary<string, string>>("user.get", new { id = 1 }, TestContext.Current.CancellationToken);
        Assert.Equal("n1", result!["name"]);
        Assert.NotNull(client.LastRequestId);
        Assert.Contains("user.get", stub.LastBody);
    }

    [Fact]
    public async Task InvokeAsyncRpcErrorThrowsEdgeRpcException()
    {
        var stub = new StubHttp(_ => JsonResponse(new { ok = false, code = "E403", message = "denied" }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret");
        var ex = await Assert.ThrowsAsync<EdgeRpcException>(() => client.InvokeAsync<string>("m", null, TestContext.Current.CancellationToken));
        Assert.Equal("E403", ex.Code);
        Assert.Contains("denied", ex.Message);
        Assert.Null(ex.SubCode); // absent on the wire stays absent - no fabricated detail
    }

    [Fact]
    public async Task InvokeAsyncRpcErrorCapturesSubCodeAndSubMessage()
    {
        var stub = new StubHttp(_ => JsonResponse(new { ok = false, code = "10401", message = "unauthorized", subCode = "edge.session-invalid", subMessage = "sessionKey expired or does not exist" }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret");
        var ex = await Assert.ThrowsAsync<EdgeRpcException>(() => client.InvokeAsync<string>("m", null, TestContext.Current.CancellationToken));
        Assert.Equal("10401", ex.Code);
        Assert.Equal("edge.session-invalid", ex.SubCode); // machine-branching detail survives the wire
        Assert.Equal("sessionKey expired or does not exist", ex.SubMessage);
    }

    [Fact]
    public async Task InvokeAsyncHttpErrorThrowsWithStatusCode()
    {
        var stub = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret");
        var ex = await Assert.ThrowsAsync<EdgeRpcException>(() => client.InvokeAsync<string>("m", null, TestContext.Current.CancellationToken));
        Assert.Equal("500", ex.Code);
    }

    [Fact]
    public async Task InvokeVoidSendsRequestWithoutReturn()
    {
        var stub = new StubHttp(_ => JsonResponse(new { ok = true, code = "0", message = "" }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret");
        await client.InvokeVoidAsync("ping", new { t = 1 }, TestContext.Current.CancellationToken);
        Assert.Contains("ping", stub.LastBody);
        Assert.NotNull(client.LastRequestId);
    }
    [Fact]
    public void EnvelopeContextProducesIdenticalWireJson()
    {
        var request = new EdgeRpcRequest
        {
            ClientId = "cid",
            Method = "user.get",
            Scheme = EdgeAuthScheme.Hmac,
            Credential = "sig",
            Timestamp = 1700000000000,
            Nonce = "n",
            RequestId = "r1",
            Params = JsonSerializer.SerializeToElement(new { id = 1, name = "x" }),
        };

        var reflectionJson = JsonSerializer.Serialize(request, EdgeJsonOptions.Default);
        var generatedJson = JsonSerializer.Serialize(request, EdgeEnvelopeJsonContext.Default.EdgeRpcRequest);

        Assert.Equal(reflectionJson, generatedJson);
        Assert.Contains("\"scheme\":\"hmac\"", generatedJson);
    }

    [Fact]
    public void JsonElementParamsProduceSameSignatureAsObjectParams()
    {
        const string method = "user.get";
        const long timestamp = 1700000000000;
        const string nonce = "nonce";
        const string requestId = "rid";
        var objectParams = new { id = 1, name = "x" };
        var elementParams = JsonSerializer.SerializeToElement(objectParams, EdgeJsonOptions.Default);

        var objectSignature = EdgeSigner.SignHmac(method, timestamp, nonce, requestId, objectParams, "secret");
        var elementSignature = EdgeSigner.SignHmac(method, timestamp, nonce, requestId, elementParams, "secret");

        Assert.Equal(objectSignature, elementSignature);
    }

    [Fact]
    public async Task InvokeAsyncWithJsonElementParamsAndTypeInfoRoundtrips()
    {
        var stub = new StubHttp(_ => JsonResponse(new
        {
            ok = true,
            code = "0",
            message = "",
            data = new { name = "n1" },
        }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret", EdgeAuthScheme.Hmac);
        var parameters = JsonSerializer.SerializeToElement(new { id = 7 }, EdgeJsonOptions.Default);

        var result = await client.InvokeAsync("user.get", parameters, TestJsonContext.Default.UserDto, TestContext.Current.CancellationToken);

        Assert.Equal("n1", result!.Name);
        Assert.NotNull(stub.LastBody);
        using var body = JsonDocument.Parse(stub.LastBody!);
        Assert.Equal(7, body.RootElement.GetProperty("params").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task InvokeVoidWithJsonElementParamsSendsRequest()
    {
        var stub = new StubHttp(_ => JsonResponse(new { ok = true, code = "0", message = "" }));
        var client = new EdgeClient(new HttpClient(stub) { BaseAddress = new Uri("https://edge.test") }, "cid", "secret");
        var parameters = JsonSerializer.SerializeToElement(new { t = 2 }, EdgeJsonOptions.Default);

        await client.InvokeVoidAsync("ping", parameters, TestContext.Current.CancellationToken);

        Assert.Contains("ping", stub.LastBody);
    }

    public sealed record UserDto
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(UserDto))]
    public sealed partial class TestJsonContext : JsonSerializerContext;
}
