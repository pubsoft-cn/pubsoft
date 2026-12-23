---
purpose: PubSoft.Edge 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-18
---

# PubSoft.Edge

服务端 Edge RPC 网关——单 POST 入口按 `method` 分发到 handler，支持可插拔凭证方案、会话管理与限流。

作为小程序、H5、三方应用与设备的统一客户端入口。

## 接入

```csharp
builder.Services.AddEdgeGateway();
builder.Services.AddEdgeInMemorySession(TimeSpan.FromHours(2));
builder.Services.AddSingleton<IEdgeSignKeyProvider, MySignKeyProvider>();
builder.Services.AddEdgeRateLimiting(builder.Configuration);
builder.Services.AddEdgeHandler<PingHandler>();

var app = builder.Build();
app.UseEdgeRateLimiting("/rpc");
app.UseEdgeGateway("/rpc");
```

## Handler

```csharp
public class PingHandler : EdgeHandlerBase<PingParams>
{
    public override string Method => "demo.ping";

    protected override Task<EdgeRpcResponse> ExecuteAsync(PingParams p, EdgeContext ctx, CancellationToken ct)
        => Task.FromResult(Success(new { ok = true }));
}
```

- `IEdgeHandler.Schemes` 声明接受的方案（默认 Hmac + Session）；`[EdgeScheme(...)]` 覆盖
- `EdgeContext` 暴露 `ClientId`、`RequestId`、`Session`（+ `UserId`/`MemberId`/`Roles`/`Token`）
- 业务错误抛 `EdgeException(code, message)`

## 错误模型

错误采用开放平台式分层（支付宝/淘宝开放网关约定）：网关恒返回 HTTP 200，线上报文携带 `code` + `subCode` 与人读 `message`/`subMessage`。

- **`code` 是粗类**（`EdgeErrorCodes`，镜像 HTTP 语义：`10400` 格式错误、`10401` 认证失败、`10403` 越权、`10404` 不存在、`10409` 冲突、`10413` 超限、`10429` 限流、`10500/10503/10504` 服务端）。只用于粗粒度重试/升级决策——按设计多个不同错误情形共享同一值。
- **`subCode` 是客户端编程分支所依据的机器可读明细。** 网关错误携带下表稳定的 `EdgeSubCodes` 词表；**不要解析 `message` 做分支**。客户端经 `EdgeRpcException.SubCode`/`SubMessage` 获取两个字段。

| subCode | 含义 | 典型客户端处置 |
|---|---|---|
| `edge.malformed-envelope` | 请求 JSON 解析失败 | 修序列化；不重试 |
| `edge.missing-method` / `edge.missing-client-id` / `edge.missing-nonce` / `edge.missing-session-key` | envelope 必填字段缺失 | 修客户端；不重试 |
| `edge.invalid-params` / `edge.invalid-argument` | params 反序列化/校验失败 | 修调用；不重试 |
| `edge.invalid-timestamp` | timestamp 超出容忍窗 | 校准客户端时钟后重试 |
| `edge.payload-too-large` | envelope 超过配置上限 | 缩减载荷或调高宿主上限 |
| `edge.method-not-found` | method 未注册 | 核对方法名/目录 |
| `edge.invalid-signature` | 签名验证失败 | 检查密钥对/规范化；不盲目重试 |
| `edge.nonce-reused` | nonce 已消费——重放 | 安全信号；排查，切勿用同一 nonce 重试 |
| `edge.session-invalid` | sessionKey 过期或不存在 | 重新登录后重试一次 |
| `edge.scheme-not-accepted` / `edge.unknown-scheme` / `edge.client-not-configured` | scheme/客户端配置不匹配 | 修客户端配置 |
| `edge.rate-limited` / `edge.failure-rate-limited` | 总量/失败限流命中 | 按 `Retry-After` 退避；失败限流还意味着停止重放坏调用 |
| `edge.sign-service-not-configured` / `edge.nonce-store-not-configured` / `edge.session-service-not-configured` | 宿主装配缺失 | 服务端 bug——升级给宿主运维 |
| `edge.auth-error` | 认证过程异常 | 稍后重试；持续则升级 |

业务 handler 抛 `EdgeException(code, message, subCode, subMessage)`——`code` 从 `EdgeErrorCodes` 选粗类，sub-code 用**业务命名空间下自有的稳定词表**（如 `inventory.insufficient-stock`）；`edge.*` 命名空间保留给网关。业务 sub-code 按已发布 API 契约维护：稳定、可枚举、文档化。

## 凭证方案

| 方案 | 凭证 | 用途 |
|---|---|---|
| `hmac` | HMAC-SHA256 签名 | 三方应用、设备（默认） |
| `session` | sessionKey | 小程序/H5 登录后 |
| `md5` | MD5 签名 | 无法用 HMAC 的遗留客户端 |

`md5` 仅用于兼容且默认 fail-closed：只有 `IEdgeSchemePolicy` 把该客户端显式 pin 到 `EdgeAuthScheme.Md5` 时网关才接受；未配置或不约束 scheme 的策略不会启用它。

**重放防护（必需）：** 签名请求（`hmac`/`md5`）必须携带唯一 `nonce`；网关通过 `INonceStore` 原子消费每个 nonce，签名时间窗内的重放一律拒绝。宿主须注册存储——单节点可用 `PubSoft.Security.MemoryNonceStore`，多节点网关须用分布式实现（如 Redis 支持）。未注册存储时签名验证 fail-closed。
| `none` | — | 登录/公开端点 |

## 会话

`EdgeSessionManager` 签发 `{clientId}:{appId}:{guid}`；`IEdgeSessionStore` 可插拔（默认内存——多实例请接分布式存储）。在 DI 中注册 `TimeProvider` 可让会话过期校验与测试共用同一时钟；未注册时两者使用 `TimeProvider.System`。

为兼容既有行为，`AddEdgeInMemorySession`/`AddEdgeSession<TStore>` 默认滑动续期：每次验证成功都把过期时间按配置窗口向后推。若会话背靠固定生命周期的后端 token，应改用固定窗口注册：

```csharp
builder.Services.AddEdgeInMemoryFixedWindowSession(TimeSpan.FromHours(2));
// 或分布式 store：
builder.Services.AddEdgeFixedWindowSession<MyDistributedEdgeSessionStore>(TimeSpan.FromHours(2));
```

固定窗口验证绝不延长原始绝对过期时间。宿主必须让后端 token 生命周期覆盖整个 session 窗口（或缩短 session 窗口）；否则仍然有效的 sessionKey 可能暴露一个已经过期的后端凭据。手工构造 `EdgeSessionManager` 时可用 `SlidingRenewalEnabled = false` 表达同一姿态。多实例网关无论选择哪种模式都必须接分布式 `IEdgeSessionStore`；内存 store 是进程本地状态且不跨重启保留。sessionKey 在整个窗口内仍是 bearer 凭据：与 refresh-token 轮换不同，它没有重用检测，因此必须只在 TLS 内携带，在登出或可疑时立即撤销；威胁模型需要时，宿主侧应补充异常监控（并行使用、不可能的网络位置迁移、异常 client/app 组合）。

## 远端签名密钥

`AddRemoteEdgeSignKeys` 注册单例 `RemoteEdgeSignKeyProvider`（同时实现 `IEdgeSignKeyProvider` 与 `IEdgeSchemePolicy`）——适用于签名密钥托管在远端凭证注册表而非静态配置的场景：

```csharp
builder.Services.AddRemoteEdgeSignKeys(o =>
{
    o.FetchKeys = ct => registry.GetMyEdgeCredentialsAsync(ct); // 宿主注入；故障时返回 null
    o.LocalKeys = builder.Configuration.GetSection("Edge:SignKeys")
        .Get<Dictionary<string, string>>();                      // 可选本地兜底
});
```

- `FetchKeys`（必填）——拉取本服务的 `EdgeSignKeyEntry` 列表（`ClientId`/`SecretKey`/可选 `Scheme` 约束）。注册表调用通常需要调用方自身凭证（自域收窄），凭证在委托内提供——PubSoft 不绑定具体注册表 SDK。
- 刷新：启动时一次，之后每 `RefreshInterval`（默认 5 分钟）。拉取失败或返回 null 时保留上次可用密钥池。冲突时注册表条目覆盖 `LocalKeys`。
- 首次成功拉取前，密钥 miss 会触发一次同步拉取（上限 `RefreshOnMissTimeout`，默认 10 秒；可用 `RefreshOnMiss=false` 关闭）——避免冷启动拒绝。`RefreshOnMissTimeout` 约束**每次注册表拉取本身**（含后台刷新与等待 in-flight 刷新的时间）：超时即 fail-closed，超时委托被协作取消并放弃（迟到结果丢弃，由下一次计划刷新取代），因此卡死的注册表客户端不能无限期阻塞查找或锁死密钥轮换。注册表确实较慢的宿主应调大该值。
- `Scheme` 映射到 `IEdgeSchemePolicy`（`hmac`/`md5`/`session`/`none`；未知值不约束非 MD5 方案）。未知 clientId 返回 null，网关 fail-closed。`md5` 仅在显式 `md5` pin 时接受，绝不因策略缺失或不约束而放行。
- 降级状态可观测：provider 同时实现 `IEdgeSignKeyPoolStatus`（`Source` = `LocalFallback`/`Remote`/`Degraded`、`LastFetchSucceededUtc`、`LastFetchError`）。`Degraded` 在**任何**拉取失败/超时后报告——包括首次拉取从未成功的初始注册表故障（`LocalFallback` 仅表示首个拉取结果未知前的启动态）——注册表持续故障时按设计继续服务上次可用池或本地兜底密钥。把状态接入 readiness，让降级显形而非只剩一条 warning 日志。
- 注意：条目持明文对称密钥——这是第三方签名协议的密钥托管，不是服务间认证。密钥轮换在一个 `RefreshInterval` 内传播到验签方。

## OpenAPI（opt-in）

单端点 method 分发对 Swashbuckle 不可见，网关因此自产文档——由已注册的 `IEdgeHandler` 集合 + handler/params 的 XML 注释反射生成：

```csharp
builder.Services.AddEdgeGateway(o => o.EnablePseudoPaths = true);
builder.Services.AddEdgeOpenApi(builder.Configuration); // Edge:OpenApi
app.MapEdgeOpenApi("/rpc");
```

- `GET /edge/openapi.json`——OpenAPI 3.0.3：真实 envelope 端点 + 每方法一条伪路径 + `x-edge-methods` 目录
- `GET /edge/docs`——Swagger UI（CDN 资源，可用 `Edge:OpenApi:UiEnabled=false` 关闭）
- `EnablePseudoPaths`（默认关）——接受 `POST /rpc/{method}`，路径尾段覆盖 `envelope.method`；限流同样覆盖伪路径，文档只在开启时列出伪路径。`hmac`/`md5` 请求的签名串必须按**路径中的 method** 计算（网关在验签前覆盖 `envelope.method`）
- 文档暴露完整方法目录——**默认仅 Development 环境映射**（`DevelopmentOnly`）；非 dev 需显式置 false 并自行按网络/鉴权管控
- Edge 凭证位于 JSON envelope body 内，标准 OpenAPI `securitySchemes` 无法诚实表达（apiKey 位置只允许 query/header/cookie）。文档因此使用 `x-edge-auth` 扩展与 `x-edge-methods` 里的逐方法 `schemes`，不伪装成标准 apiKey 位置。
- params 的 `required` 表示 wire 上必须出现该 key。普通非空 CLR 属性不会自动 required，因为 `System.Text.Json` 接受其缺失并使用构造/默认值；只有显式 serializer-required 元数据才算。可空值类型/引用标注会输出为 OpenAPI `nullable` 元数据。
- `/edge/docs` 从 CDN 加载 Swagger UI（`SwaggerUiCssUrl`/`SwaggerUiBundleUrl`）——离线或高加固部署请自托管资源或 `UiEnabled=false`
- `/edge/*` 默认值有意带命名空间，可与 `PubSoft.AspNetCore.Docs`（`/docs` + `/docs/catalog`）以及宿主自身 OpenAPI 面共存。
- `subMessage` 携带原始上游/传输层细节（如 `HttpRequestException.Message`，可能包含内部主机名）——定位为集成方诊断字段，不是 C 端文案；响应直达终端用户时请在 handler/宿主层抑制

## 配置

- `Edge:Gateway:TimestampToleranceSeconds`——签名时间窗（默认 300 秒，0 关闭）
- `Edge:Gateway:EnablePseudoPaths`——接受 `POST /rpc/{method}` 伪路径（默认 false）
- `Edge:Gateway:MaxEnvelopeBytes`——请求 envelope 大小上限（默认 1 MiB），超限在解析前以 10413 拒绝，约束认证前 JSON 解析的内存/CPU；按最大合法 params 载荷调整
- `Edge:RateLimit:*`——按 clientId/方案/IP 的限流 + 失败限流；`QueueLimit` 让有限数量的超额请求按 FIFO 顺序等待后续窗口，而不是立即拒绝。envelope 的 clientId/method 是**未认证输入**：`PerIpPermitLimit`/`PerIpFailurePermitLimit`（默认 2000/100）是无条件按 IP 聚合上限，约束任意 clientId/method 轮换的总量；`MaxClientIdsPerIp`（默认 32）限制单 IP 可声明的 clientId 基数，超额退化到共享 IP+scheme 桶；`MaxPartitions`（默认 50000）为计数器字典容量上限，容量耗尽时新分区共享单个 overflow 桶——内存在分布式轮换攻击下仍有界。按 IP 统计依赖可信代理由 `UseForwardedHeaders` 还原真实客户端 IP（置于限流之前），共享出口/NAT 场景需按部署调上限
- `Edge:OpenApi:*`——文档/UI 路径（默认 `/edge/openapi.json` + `/edge/docs`）、标题、clientId 示例
