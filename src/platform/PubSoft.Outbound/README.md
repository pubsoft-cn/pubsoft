---
purpose: package-level hosting guide for PubSoft.Outbound
audience: integrating host developers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# PubSoft.Outbound

**English** | [简体中文](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Outbound/README.zh-CN.md)


`PubSoft.Contracts` defines framework-neutral API requests/responses, `[ApiOperation]` and `[ApiField]` metadata, naming policies, and normalization/validation contracts. `PubSoft.Outbound` adds assembly scanning, alias lookup, parameter construction, response mapping, and provider dispatch.

```csharp
using PubSoft.Contracts;
using PubSoft.Outbound;

[ApiOperation("records.read", Aliases = new[] { "records.get" }, Verb = ApiHttpVerb.Get)]
public sealed class ReadRecordRequest : IApiRequest<ReadRecordResponse>, IContractValidator
{
    [ApiField("record_id", IsRequired = true, Source = FieldSource.Query)]
    public string? RecordId { get; set; }

    public bool Validate(out string? error)
    {
        error = Guard.Required("record_id", RecordId);
        return error is null;
    }
}
```

Register the request assembly with `AddOutboundContracts(options => options.Assemblies.Add(...))`, register one or more `IOutboundProvider` implementations, then resolve `IOutboundEngine`. Provider selection requires exactly one matching provider; no match and ambiguous matches fail before execution. The engine invokes `IContractNormalizer`, validates required fields and then invokes `IContractValidator` when implemented, and passes the explicit profile ID, tenant ID, operation ID, and cancellation token to the provider. A registered `RequiredValidator` delegate is authoritative; attribute-based reflection validation runs only when that delegate is absent.

`IOutboundSdk` requires an explicit tenant ID; the SDK does not infer tenant scope or authorize a tenant/profile choice. The host remains responsible for authentication, tenant/profile authorization, credentials and secret storage, HTTP transport, retry/idempotency policy, logging/redaction, rate limits, and provider lifecycle.

## Request/Response Mapping

`ContractRequestBuilder` excludes `FieldSource.Header` by default, honors field order, `IgnoreIfNull` and `IgnoreIfDefault`, and supports flattening nested fields. Duplicate wire names and flatten cycles fail with an exception. `ContractResponseMapper`, `ContractJsonDeserializer`, and `DictionaryResponseMapper` map only fields declared with `[ApiField]`; conversion errors propagate rather than silently becoming zero values.

`ApiFieldAttribute.IsEncrypted` is descriptive metadata only. It does not encrypt or redact values. Do not place secrets in request contracts unless a provider explicitly handles them securely; header-source exclusion is only a parameter-builder behavior, not a general data-loss-prevention boundary.

## Trimming and Native AOT boundary

The default pipeline (assembly scanning, attribute metadata resolution, `[ApiField]`-driven request building, attribute-driven response mapping, runtime-typed JSON conversion) uses reflection; those entry points carry `RequiresUnreferencedCode` / `RequiresDynamicCode` and remain JIT-only.

A fully delegate-driven pipeline exists for AOT/trimming hosts - every reflection step has a compile-time counterpart:

| Reflection path (JIT) | Delegate path (AOT-safe) |
|---|---|
| `AddOutboundContracts` + `options.Assemblies` scan | `AddOutboundEngine()` + `IOutboundContractRegistry.Register(metadata)` with a hand-built `ApiContractMetadata` |
| `ContractRequestBuilder.BuildParams(request)` (`[ApiField]` discovery) | `OutboundContractFieldSet.BuildParams(request)` - per-field `Func<object, object?>` getters; set `DefaultValue`/`ShouldOmit` for `IgnoreIfDefault` (no reflection to recover the CLR default) |
| `RequiredFieldValidator` attribute scan inside the engine | `ApiContractMetadata.RequiredValidator` delegate on the registered metadata |
| `ContractResponseMapper` / `ContractJsonDeserializer` | Source-generated `JsonSerializer.Deserialize(element, MyContext.Default.TResponse)` inside your provider |

```csharp
services.AddOutboundEngine();

// at host startup
registry.Register(new ApiContractMetadata
{
    OperationId = "records.read",
    RoutePrefix = "records",
    RouteAction = "read",
    RequestType = typeof(ReadRecordRequest),
    ResponseType = typeof(ReadRecordResponse),
    RequiredValidator = r => ((ReadRecordRequest)r).RecordId is null ? "record_id required." : null
});

var fields = new OutboundContractFieldSet(
[
    new OutboundContractField("record_id", FieldSource.Query, EmitBehavior.IgnoreIfNull, false,
        r => ((ReadRecordRequest)r).RecordId)
]);
var parameters = fields.BuildParams(request);
```

Residual honesty: `OutboundEngine.ExecuteAsync` still carries the annotation because the JIT fallback branch exists; when every contract is registered with delegates, no reflection executes at runtime. `Register` is fail-closed - duplicate operation ids/aliases and repeat request-type registration throw.

## Public API surface

_Generated from the package public API surface (enforced by PublicApiAnalyzers)._

- `Microsoft.Extensions.DependencyInjection`: `OutboundServiceCollectionExtensions`
- `PubSoft.Outbound`: `ContractJsonDeserializer` `ContractRequestBuilder` `ContractResponseMapper` `DictionaryResponseMapper` `ExternalOutboundSdk` `IOutboundContractRegistry` `JsonValueConverter` `OutboundContractField` `OutboundContractFieldSet` `OutboundContractMetadataResolver` `OutboundContractOptions` `OutboundContractRegistry` `OutboundEngine` `RequiredFieldValidator`

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).

**(options & records)**

`ApiName`, `DefaultValue`, `Flatten`, `Getter`, `NamingPolicy`, `NestedFields`, `ShouldOmit`, `Source`

<!-- pubsoft:api-surface:end -->

