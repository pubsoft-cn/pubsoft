---
purpose: PubSoft.AspNetCore.Docs 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-18
---

# PubSoft.AspNetCore.Docs

[English](README.md) | **简体中文**

面向 ASP.NET Core 服务的自托管 API 文档——从 `EndpointDataSource` + XML 注释、
有界 CLR 类型 schema 与可选语义 overlay 生成契约目录，附带嵌入式 docs 页；
TypeScript/C# 客户端生成器与 AI handoff 生成器随 NuGet 包分发。不依赖 Swashbuckle。

## 范围与保障

- 这是**内部交接目录**，不是 OpenAPI 实现——喂不了标准 OpenAPI 工具链
  （Swagger UI 导入、REST 插件、OpenAPI codegen）；嵌入页只读，刻意不提供
  try-it-out 在线调用面。
- 复杂参数与声明返回类型会展开为**有界 CLR 反射 schema**。这覆盖了最常见的
  “input DTO 不透明”文档缺口，但不是序列化器级 OpenAPI schema 保真：自定义
  converter、运行时多态、验证行为、宿主 JSON 命名策略都不在该模型内。
- schema 受深度/属性数/节点数预算约束；循环与截断显式标注
  （`truncated` + `truncatedReason`），不静默省略。
- catalog 暴露服务**全量路由表以及 CLR 类型/属性名**——opt-in 且**默认仅
  Development 环境映射**（`DevelopmentOnly`）；非 dev 需显式置 false 并配合
  `RequireAuthorization`/网络门控。
- catalog 每进程构建一次并缓存；动态改路由后调 `Invalidate()` 重建。

## 安全说明

- 文档页对所有渲染内容（summary/note/example/schema 名称与注释）做 HTML 实体
  转义——XML 注释和 overlay 文本无法注入标记。
- MD/JSON 导出全部在**客户端**基于已加载 catalog 生成，不新增服务端暴露面；
  下载文件名做 `[\w.-]+` 过滤。
- `apigen.mjs` 把 catalog 当不可信数据处理：路由模板先转义 `` ` ``/`$` 再还原
  参数插值；doc 注释转义 `*/`；example 只做**类型推断**，值不落进生成代码。
- `apihandoff.mjs` 是离线投影器，不新增运行时端点。输出会暴露路由、字段、枚举、
  auth 标签与业务词汇，敏感度不低于 catalog；喂给外部模型前应评审/脱敏，overlay
  example 不应离宿主时使用 `--no-examples`。
- overlay 路径来自宿主配置（非请求输入）；损坏的 overlay JSON 被捕获不阻断服务。
- `DevelopmentOnly`（默认 true）在非 Development 环境完全不映射；
  `RequireAuthorization` 为极少数非 dev 暴露场景追加鉴权门。catalog 为只读 GET，
  无 CSRF 面。

## 装配

```csharp
builder.Services.AddPubSoftApiDocs(o =>
{
    o.Title = "My Service API";
    o.CatalogPath = "/docs/catalog";
    o.PagePath = "/docs";                 // null = 只要 JSON catalog
    o.OverlayPath = "configs/api-docs-overlay.json";
    o.RequireAuthorization = false;       // true → 两个端点都 RequireAuthorization()

    // 可选：告诉目录宿主自定义权限 filter 的语义。
    // 没有确定答案时返回 null —— unknown 是诚实回退。
    o.AuthDetector = ep => ep.Metadata.Any(m => m is MyRequirePermissionFilter)
        ? "permission"
        : null;

    // schema 预算（示例值即默认值）；大型 DTO 图需显式调高。
    o.IncludeTypeSchemas = true;
    o.MaxSchemaDepth = 2;
    o.MaxSchemaProperties = 32;
    o.MaxSchemaNodes = 128;

    o.GroupBy = (method, path) => path.StartsWith("/api/report") ? "reports" : "misc";
    o.ExtraEndpoints.Add(new ApiDocExtraEndpoint { Method = "WS", Path = "/ws", ... });
});
app.MapPubSoftApiDocs();
```

## catalog schema

启用 `IncludeTypeSchemas` 时，controller 参数携带 `schema`，声明返回类型携带
`responseSchema`。
典型复杂 query DTO 会变成字段可见：

```json
{
  "name": "input",
  "at": "Query",
  "type": "TaskListInput",
  "schema": {
    "kind": "object",
    "type": "TaskListInput",
    "clrType": "Acme.Tasks.TaskListInput",
    "fields": [
      { "name": "ProjectId", "kind": "primitive", "type": "Int64",
        "nullable": true, "required": false, "canWrite": true, "doc": "Project id." }
    ]
  }
}
```

schema `kind` 为 `primitive`、`enum`、`object`、`array`、`dictionary` 或 `opaque`。
对象字段使用 CLR 属性名；只有显式 `[JsonPropertyName]` 时才输出 `jsonName`。
`enum` 节点含 `enumValues`；集合节点用 `element`（dictionary 另有 `key`）。
接口/抽象类型标注 `open`，因为具体实现可能携带更多形状。反射不会无限跟随
框架/基础设施对象图：深度、属性数与总节点截断都会在 JSON 中显式出现。catalog
刻意保留全部 action 参数及其 binding-source 分类，包括 `CancellationToken`、
方法注入服务等非 wire 的 `Special`/`Services` 条目；下游生成器再把这个完整
catalog 投影到 wire 面。

## auth 标注

auth 标注优先级：

1. overlay `auth`；
2. 宿主 `AuthDetector`——用于自定义权限 filter 或宿主全局策略事实；
3. `DetectAuthMetadata` 为 true 时的内建 metadata 检测；
4. `unknown`。

内建检测识别 `IAuthorizeData` endpoint metadata 与 MVC
`IAuthorizationFilter`/`IAsyncAuthorizationFilter` 实例，包括全局注册并物化进
endpoint metadata 的 `AuthorizeFilter`。`AllowAnonymous` 标注为 `open`。
内建正向标签保持 `jwt` 是为了 catalog 兼容；应读作“检测到授权要求”，不是
“认证方案一定是 JWT”的证明。自定义 action filter（如权限过滤器）不会被猜测——
必须显式接 `AuthDetector` 或 overlay。

## overlay 文件

```json
{
  "endpoints": {
    "GET /api/v2/report/overview": {
      "group": "reports", "note": "金额单位元", "auth": "open",
      "example": { "totalAmount": 52334754.25 }
    }
  },
  "extra": [
    { "method": "WS", "path": "/ws/v2", "group": "realtime", "summary": "订单推送" }
  ]
}
```

key 为 `"METHOD /path"`；`example` 同时驱动文档页渲染和 client 生成器的
**示例驱动类型推断**。

## 客户端生成

`apigen.mjs` 随 NuGet 包发布在 `tools/apigen.mjs`；包同时通过 `buildTransitive`
注入 `PubSoftApiGenPath` MSBuild 属性。消费方不需要 PubSoft 源码 checkout，
也不需要额外 npm 依赖：

```xml
<Target Name="GenerateApiClient">
  <Exec Command="node &quot;$(PubSoftApiGenPath)&quot; http://localhost:5090/docs/catalog -o src/api/api-client.ts" />
</Target>
```

也可从还原后的包路径直接调用（`<version>` 为消费方实际还原版本）：

```bash
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apigen.mjs \
  http://localhost:5090/docs/catalog -o src/api/api-client.ts
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apigen.mjs \
  http://localhost:5090/docs/catalog --lang cs --name Acme -o AcmeClient.cs
```

TS 产出 `api.getXxx()` / `api.postXxx()`；有 `example` 的端点推断出精确返回接口，
无示例的返回 `Promise<unknown>`。C# 产出基于 `HttpClient` 的 `<Name>Client`；
当 example 推断出响应类型时，负载生成 `record` 类型且文件附带 source-gen
`<Name>JsonContext`；无 example 的端点读取为 `JsonElement?`。精确响应读取走
source generation，`object?` body 序列化仍依赖反射。当前生成器的精确类型仍以
overlay example 为准；catalog schema 是文档数据，尚不能替代 example。生成器只输出 wire 输入：`Special`/`Services`
参数会被省略，`Query`/`Body`/`Path` 受支持；出现其他 binding source（如
`Header`、`Form`、`FormFile`、`Custom` 或语义含混的 `ModelBinding`）时生成直接
失败，而不是静默产出错误 client。`{id:long}` 这类 ASP.NET route constraint 会从
生成 client 的 wire path 中规范化移除；path 参数按 catalog 元数据推断类型并做
URL 编码。TypeScript client 中，对象型 query 输入会递归展开为
ASP.NET model-binding 键形（`input.ProjectId`、`input.Ids[0]`、
`input.Nested.Label`），不再作为单个标量对象值序列化；C# client 接收已按
wire 形状展开好的 query 字典。需要 Node >= 18；catalog 默认仅 Development
映射，按 dev 宿主生成或用 `--header` 带凭证。PubSoft 贡献者仍可使用源码仓
`scripts/apigen.mjs` 正本。

## AI handoff 生成

`apihandoff.mjs` 把机器可读 API 文档投影为面向 UI 设计 agent / LLM 的确定性制品。
它刻意走离线文件：不新增运行时端点，宿主可以先评审/脱敏，再让制品离开服务边界。

```xml
<Target Name="GenerateApiHandoff">
  <Exec Command="node &quot;$(PubSoftApiHandoffPath)&quot; --catalog http://localhost:5090/docs/catalog --edge-openapi http://localhost:5090/edge/openapi.json --out artifacts/api-handoff" />
</Target>
```

两个输入都可以是 URL 或保存下来的 JSON 文件，至少提供一个：

```bash
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apihandoff.mjs \
  --catalog catalog.json --out artifacts/api-handoff
node ~/.nuget/packages/pubsoft.aspnetcore.docs/<version>/tools/apihandoff.mjs \
  --catalog catalog.json --edge-openapi edge-openapi.json \
  --out artifacts/api-handoff --no-examples
```

输出文件：

- `api-facts.json`——只放传输层事实。普通 HTTP 端点保持 `kind=http`；Edge 方法保持
  `kind=edgeRpc`，携带 `method`、`gatewayPath`、可选 `pseudoPath` 与事实级 accepted
  schemes。HTTP `input.parameters` 省略非 wire 的 `Special`/`Services` 条目，同时
  保留真实 binding-source 标签。对象/枚举 schema 按确定性结构 hash 去重。HTTP CLR
  属性的 wire 名带 `wireNameSource`，因为 camelCase 通常只是推断，不是框架级保证。
- `ui-handoff.json`——面向 UI agent 的资源投影：推断的列表筛选、表格列、表单、
  低置信度 `*Id` 关系提示，并携带 confidence/evidence 元数据。
- `api-handoff.md`——适合直接进 prompt 的低噪声摘要，明确禁止消费模型补造 unknown。

相同输入的输出是确定性的（不写 wall-clock 时间戳）。unknown 是一等公民：HTTP auth
只是 `label-only`，因为 catalog 不知道真实执行中的认证/权限语义；HTTP
`requiredSource=catalog-metadata` 也只是 catalog/model 元数据，不证明 serializer
会拒绝缺失 JSON key；Edge RPC 响应 `data` 保持 `unknown`，因为 envelope 本身不约束业务载荷。可用
`--wire-naming camelCase|preserve|unknown` 控制 HTTP CLR 属性 wire 名推断，用
`--no-examples` 删除全部 example 载荷。生成器要求 Node >= 18。PubSoft 贡献者可使用
源码仓 `scripts/apihandoff.mjs` 正本；`scripts/verify-apihandoff.sh` 是夹具门禁。

## Options

| 选项 | 默认值 | 含义 |
|---|---|---|
| `CatalogPath` | `/docs/catalog` | JSON catalog 端点路径 |
| `PagePath` | `/docs` | 嵌入式文档页路径；null 关闭页面 |
| `Title` | `API Docs` | 文档标题 |
| `OverlayPath` | null | overlay JSON 路径，绝对或相对 ContentRoot |
| `GroupBy` | 前两段路径 | 导航分组规则 |
| `ExtraEndpoints` | 空 | 手工 WS/非 controller 条目 |
| `RequireAuthorization` | false | catalog/page 追加 endpoint 鉴权 |
| `DevelopmentOnly` | true | 非 Development 完全不映射 |
| `DetectAuthMetadata` | true | 启用内建 endpoint/filter auth metadata 检测 |
| `AuthDetector` | null | 宿主自定义权限/认证事实探测器 |
| `IncludeTypeSchemas` | true | 输出有界参数/响应反射 schema |
| `MaxSchemaDepth` | 2 | 最大嵌套对象层数，root = 1 |
| `MaxSchemaProperties` | 32 | 每个对象节点最大属性数 |
| `MaxSchemaNodes` | 128 | 每个参数/响应 root 的总 schema 节点预算 |
| `IncludeNonActionEndpoints` | false | 非 controller 端点也入目录 |

## 宿主剩余责任

- overlay example 必须按契约评审并保持真实；过期 example 会产出过期 client。
- 宿主若在 endpoint authorization metadata 管线外使用自定义权限 filter，必须实现
  `AuthDetector`；否则这些端点诚实地保持 `unknown`。
- 非 development 暴露必须显式门控。catalog 揭示的是路由和类型形状，不只是手写描述。
- 若外部工具互操作或浏览器 try-it-out 是真实需求，需单独提供标准 OpenAPI；本包
  刻意不覆盖这两项。
- JSON serializer/model-binding 行为由宿主配置。反射 schema 是 CLR 文档模型，
  不承诺覆盖每一个自定义运行时转换。
- 生成的 handoff 制品按敏感 API 表面导出物处理。发给外部 LLM 前评审/脱敏，必要时
  使用 `--no-examples`，并禁止消费模型把 `unknown` 猜成事实。凭证用 `--header` 传递，
  不要把 token 嵌进输入 URL；source input 字符串会写入制品 provenance。

## 公共 API 面

- `PubSoft.AspNetCore.Docs`：`ApiDocExtraEndpoint` `ApiDocsCatalogService`
  `ApiDocsExtensions` `ApiDocsOptions`
