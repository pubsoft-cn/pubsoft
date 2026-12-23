---
purpose: PubSoft.Outbound 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Outbound

[English](README.md) | **简体中文**

`PubSoft.Contracts` 定义框架无关的 API request/response、`[ApiOperation]`/`[ApiField]` 元数据、命名策略与归一化/校验契约；`PubSoft.Outbound` 增加程序集扫描、alias 查找、参数构建、响应映射与 provider 分发。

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

## 引擎与分发

`AddOutboundContracts(options => options.Assemblies.Add(...))` 注册 request 所在程序集，注册一个或多个 `IOutboundProvider`，然后解析 `IOutboundEngine`。provider 选择要求恰好一个匹配——无匹配与歧义匹配都在执行前失败。引擎先执行 `IContractNormalizer`、校验必填字段，再对实现了 `IContractValidator` 的类型执行校验，并把显式 profile ID、tenant ID、operation ID 与取消 token 传给 provider。若注册元数据提供 `RequiredValidator` 委托，它是唯一的必填校验路径；仅在委托缺省时才回退到 attribute 反射校验。

`IOutboundSdk` 要求显式 tenant ID——SDK 不推断租户 scope、不授权 tenant/profile 选择。宿主仍负责认证、tenant/profile 授权、凭证与密钥存储、HTTP transport、重试/幂等策略、日志/脱敏、限流与 provider 生命周期。

## 请求/响应映射

`ContractRequestBuilder` 默认排除 `FieldSource.Header`，遵循字段顺序、`IgnoreIfNull`/`IgnoreIfDefault`，支持嵌套字段 flatten；重复 wire name 与 flatten 循环直接抛异常。`ContractResponseMapper`/`ContractJsonDeserializer`/`DictionaryResponseMapper` 只映射 `[ApiField]` 声明的字段；转换错误传播而非静默变零值。

`ApiFieldAttribute.IsEncrypted` 仅为描述性元数据——不加密不脱敏。request 契约中不应放密钥，除非 provider 明确安全处理；header-source 排除仅是参数构建器行为，不是通用防泄漏边界。

## Trimming 与 Native AOT 边界

默认管线（程序集扫描、attribute 元数据解析、`[ApiField]` 驱动的 request 构建、attribute 驱动的 response 映射、runtime-typed JSON 转换）使用反射；相关入口带有 `RequiresUnreferencedCode` / `RequiresDynamicCode` 标注，仍为仅 JIT 路径。

AOT/裁剪宿主可走全委托管线——每个反射环节均有编译期对应件：

| 反射路径（JIT） | 委托路径（AOT 可用） |
|---|---|
| `AddOutboundContracts` + `options.Assemblies` 扫描 | `AddOutboundEngine()` + `IOutboundContractRegistry.Register(metadata)`，手工构造 `ApiContractMetadata` |
| `ContractRequestBuilder.BuildParams(request)`（`[ApiField]` 发现） | `OutboundContractFieldSet.BuildParams(request)`——逐字段 `Func<object, object?>` getter；`IgnoreIfDefault` 须设 `DefaultValue`/`ShouldOmit`（无反射可还原 CLR 默认值） |
| 引擎内 `RequiredFieldValidator` attribute 扫描 | 注册元数据上的 `ApiContractMetadata.RequiredValidator` 委托 |
| `ContractResponseMapper` / `ContractJsonDeserializer` | provider 内 source-generated `JsonSerializer.Deserialize(element, MyContext.Default.TResponse)` |

```csharp
services.AddOutboundEngine();

// 宿主启动时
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

诚实残余：`OutboundEngine.ExecuteAsync` 因 JIT 兜底分支存在仍带标注；当所有契约均以委托注册时，运行期不执行任何反射。`Register` fail-closed——重复 operation id/别名与重复 request type 注册均抛异常。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `OutboundServiceCollectionExtensions`
- `PubSoft.Outbound`: `ContractJsonDeserializer` `ContractRequestBuilder` `ContractResponseMapper` `DictionaryResponseMapper` `ExternalOutboundSdk` `IOutboundContractRegistry` `JsonValueConverter` `OutboundContractField` `OutboundContractFieldSet` `OutboundContractMetadataResolver` `OutboundContractOptions` `OutboundContractRegistry` `OutboundEngine` `RequiredFieldValidator`
