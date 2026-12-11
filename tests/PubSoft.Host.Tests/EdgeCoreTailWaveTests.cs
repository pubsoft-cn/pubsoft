using PubSoft.Edge;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EdgeCoreTailWaveTests
{
    [Fact]
    public void ErrorCodeConstantsAreStable()
    {
        // Coarse category layer: one constant per distinct wire value, stable forever.
        Assert.Equal("10400", EdgeErrorCodes.BadRequest);
        Assert.Equal("10401", EdgeErrorCodes.Unauthorized);
        Assert.Equal("10403", EdgeErrorCodes.Forbidden);
        Assert.Equal("10404", EdgeErrorCodes.NotFound);
        Assert.Equal("10409", EdgeErrorCodes.Conflict);
        Assert.Equal("10413", EdgeErrorCodes.PayloadTooLarge);
        Assert.Equal("10429", EdgeErrorCodes.RateLimited);
        Assert.Equal("10500", EdgeErrorCodes.InternalError);
        Assert.Equal("10503", EdgeErrorCodes.ServiceUnavailable);
        Assert.Equal("10504", EdgeErrorCodes.GatewayTimeout);
    }

    [Fact]
    public void GatewaySubCodesAreStableAndDistinct()
    {
        // The machine-readable detail layer clients branch on - every value distinct,
        // lowercase dotted, and reserved to the edge.* namespace.
        var values = typeof(EdgeSubCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Select(f => (string)f.GetValue(null)!)
            .ToArray();
        Assert.Equal(values.Length, values.Distinct().Count());
        Assert.All(values, v =>
        {
            Assert.StartsWith("edge.", v);
            Assert.Matches("^edge\\.[a-z][a-z0-9-]*$", v);
        });

        Assert.Equal("edge.malformed-envelope", EdgeSubCodes.MalformedEnvelope);
        Assert.Equal("edge.missing-method", EdgeSubCodes.MissingMethod);
        Assert.Equal("edge.missing-client-id", EdgeSubCodes.MissingClientId);
        Assert.Equal("edge.invalid-params", EdgeSubCodes.InvalidParams);
        Assert.Equal("edge.invalid-argument", EdgeSubCodes.InvalidArgument);
        Assert.Equal("edge.invalid-timestamp", EdgeSubCodes.InvalidTimestamp);
        Assert.Equal("edge.payload-too-large", EdgeSubCodes.PayloadTooLarge);
        Assert.Equal("edge.scheme-not-accepted", EdgeSubCodes.SchemeNotAccepted);
        Assert.Equal("edge.unknown-scheme", EdgeSubCodes.UnknownScheme);
        Assert.Equal("edge.client-not-configured", EdgeSubCodes.ClientNotConfigured);
        Assert.Equal("edge.invalid-signature", EdgeSubCodes.InvalidSignature);
        Assert.Equal("edge.missing-nonce", EdgeSubCodes.MissingNonce);
        Assert.Equal("edge.nonce-reused", EdgeSubCodes.NonceReused);
        Assert.Equal("edge.missing-session-key", EdgeSubCodes.MissingSessionKey);
        Assert.Equal("edge.session-invalid", EdgeSubCodes.SessionInvalid);
        Assert.Equal("edge.auth-error", EdgeSubCodes.AuthError);
        Assert.Equal("edge.method-not-found", EdgeSubCodes.MethodNotFound);
        Assert.Equal("edge.rate-limited", EdgeSubCodes.RateLimited);
        Assert.Equal("edge.failure-rate-limited", EdgeSubCodes.FailureRateLimited);
        Assert.Equal("edge.sign-service-not-configured", EdgeSubCodes.SignServiceNotConfigured);
        Assert.Equal("edge.nonce-store-not-configured", EdgeSubCodes.NonceStoreNotConfigured);
        Assert.Equal("edge.session-service-not-configured", EdgeSubCodes.SessionServiceNotConfigured);
    }

    [Fact]
    public void RpcResponseFactoriesAndEquality()
    {
        var ok = EdgeRpcResponse.Success(new { v = 1 });
        Assert.True(ok.Ok);
        Assert.NotNull(ok.Data);
        var err = EdgeRpcResponse.Error("10400", "bad");
        Assert.False(err.Ok);
        Assert.Equal("10400", err.Code);
        var sub = EdgeRpcResponse.ErrorWithSub("10400", "bad", "B1", "detail");
        Assert.Equal("B1", sub.SubCode);
        Assert.Equal("detail", sub.SubMessage);
        Assert.Equal(EdgeRpcResponse.Error("1", "m"), EdgeRpcResponse.Error("1", "m"));
    }

    [Fact]
    public void WithDiagnosticsStampsRequestContext()
    {
        var req = new EdgeRpcRequest { RequestId = "r-1", Method = "m" };
        var noActivity = EdgeRpcResponse.Error("x", "y").WithDiagnostics(req);
        Assert.Equal("r-1", noActivity.RequestId);
        Assert.Null(noActivity.TraceId); // TraceId comes from Activity.Current — null without ambient span
        using var source = new System.Diagnostics.ActivitySource("test");
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("op");
        var withActivity = EdgeRpcResponse.Error("x", "y").WithDiagnostics(req);
        Assert.Equal(activity!.TraceId.ToString(), withActivity.TraceId);
    }

    [Fact]
    public void EdgeRpcRequestDefaults()
    {
        var r = new EdgeRpcRequest();
        Assert.Equal(EdgeAuthScheme.Hmac, r.Scheme);
        Assert.Equal(string.Empty, r.ClientId);
        Assert.Equal(string.Empty, r.Nonce);
        Assert.Null(r.RequestId);
    }

    [Fact]
    public void EdgeSignResultRecord()
    {
        var ok = new EdgeSignResult(true, null, "payload");
        Assert.True(ok.Success);
        Assert.Null(ok.ErrorMessage);
        var fail = new EdgeSignResult(false, "sig bad", null);
        Assert.Equal("sig bad", fail.ErrorMessage);
    }
}
