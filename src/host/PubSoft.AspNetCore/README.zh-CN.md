---
purpose: PubSoft.AspNetCore 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.AspNetCore

[English](README.md) | **简体中文**

`PubSoft.AspNetCore` 把框架无关的 PubSoft 包适配到 ASP.NET Core 的 opt-in 中间件与端点助手。没有任何东西自动启用。宿主仍负责认证/授权策略、可信代理配置、密钥存储与中间件顺序。

## 异常处理与安全响应头

尽早注册异常处理以包裹下游中间件与端点：

```csharp
using PubSoft.AspNetCore;

app.UsePubSoftExceptionHandling();
app.UsePubSoftSecurityHeaders(new SecurityHeadersOptions
{
    ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'",
    StrictTransportSecurity = "max-age=31536000; includeSubDomains"
});
```

异常中间件把 `DomainException` 与参数错误映射 400（`DomainException.StatusCode` 可声明其他 4xx，如冲突用 409——非 4xx 回退 400）、授权异常映射 401、意外错误在生产映射为通用 500。只有 `DomainException.Message` 属于客户端契约：必须面向用户书写，禁止拼接 SQL、路径、字段内部细节、凭据或其他实现信息。框架异常 message 不是契约，会被替换为通用类别文本。不改写调用方取消或响应头已发出后的异常。开发环境响应可含异常细节/堆栈——勿对外暴露开发模式。安全头值拒绝 CR/LF。HSTS 默认仅对 HTTPS 请求输出；TLS 在可信代理终止时须在这些中间件之前配置 forwarded headers，开发环境勿盲开 HSTS。

## 请求收尾与审计

scoped 保存协调器可在成功响应开始前执行宿主注册的回调：

```csharp
services.AddPubSoftRequestSaveChanges();
```

一次调用接好服务与中间件：`Add*` 注册 `IStartupFilter` 把中间件自动挂到管线头部——`Configure` 里忘掉也不会静默失效。需要显式控制顺序时调 `app.UsePubSoftRequestSaveChanges()`——显式挂载优先生效，自动挂载实例直接放行请求，中间件仍然每请求恰好执行一次、在你选定的位置。显式调用在注册期发现服务缺失即告警。

中间件发现每个实现 `IPubSoftSaveParticipant` 的 DI 注册并在成功响应前各保存一次；`PubSoftDbContext` 与 `PubSoftUnitOfWork<T>` 实现该契约，`AddPubSoftSaveParticipant<T>`/`AddPubSoftRequestUnitOfWork<T>` 注册自定义 participant。经 scoped `PubSoftRequestSaveChanges` 注册的显式回调仍会执行。保存顺序执行、至多一次、仅对 <400 响应；多次保存非原子事务——后面的失败可能发生在前面成功保存之后。

审计 finalize 同为 opt-in，需要宿主的 audit scope 与 sink 注册。可经 `AddPubSoftAudit` 自动挂载，或调 `UsePubSoftAudit` 显式控制顺序——显式挂载优先于自动挂载实例（后者转为放行请求）。无参 `UsePubSoftAudit()` 继承 `AddPubSoftAudit` 配置的选项；仅当显式挂载确需不同捕获标志时才传显式 `AuditMiddlewareOptions`：

```csharp
services.AddPubSoftAudit(options =>
{
    options.CaptureClientIp = false;
    options.CaptureUserAgent = false;
    options.CaptureActor = false;
});
```

```csharp
app.UsePubSoftAudit(new AuditMiddlewareOptions
{
    CaptureClientIp = false,
    CaptureUserAgent = false,
    CaptureActor = false
});
```

两条路径在管线构建期跑同一注册检查：中间件挂了而 `IAuditScope`/`IAuditSnapshotSink` 未注册时，启动期告警并点名缺失服务——不再静默一行审计都不写。

Client IP 与 actor 会在管线回退、snapshot 写入前再次采集；因此即使自动挂载实例位于管线头部，也会记录下游 forwarded-header 与 authentication 中间件填充后的值，而不是冻结预处理阶段的值。

IP/User-Agent/Actor 采集默认关闭——评审隐私、代理、身份与保留要求后再启用。actor 映射由宿主经 `IAuditActorAccessor` 提供；本适配器不解释 claims。审计 sink 失败记日志，不替换应用响应。每条 snapshot 在存在 ambient W3C `Activity` 时携带其 trace id；`HttpContext.TraceIdentifier` 单独落入 `CorrelationId`，不是 `TraceId` 的回落值。两者无需 opt-in，共同作为审计行与分布式 trace、请求日志、CDC 事件流 join 的关联键。

### 请求/响应体捕获

`CaptureRequestBody`/`CaptureResponseBody`（均默认关闭）把脱敏、限长后的body摘录写入审计行——这是"知道请求发生过"与"知道请求携带了什么"的分水岭。启用后以下纪律为固定行为、不可旁路：

- **适格性**——仅捕获文本类内容：`application/json`（含 `+json` 媒体型）、`text/*`、或缺省 content type。二进制载荷与压缩响应（任何 `Content-Encoding`）跳过，不以乱码行入库。
- **抑制**——命中 `SensitivePathPatterns` 的路径（login/token/credential 类端点）整体不贡献 body，审计行落抑制标记。登录应答携带会话凭证，泄露面与密码同级，故抑制为整路径级而非字段级。
- **脱敏**——捕获的 JSON 入库前经字段级脱敏（`SensitiveBodyFields`，大小写不敏感，任意深度）。脱敏先于截断执行；不可解析的片段（mid-stream 截断的body）回落模式匹配脱敏——残缺 JSON 同样不漏凭证。非 JSON 文本原样落库：字段脱敏只对结构化内容有意义，其他形态下凭证端点的防线是路径抑制。
- **边界**——摘录上限 `MaxCapturedBodyLength` 字符（默认 8192），超出追加截断标记。响应捕获用有界 tee 流：字节原样透传，内存占用不随响应大小增长，流式响应不受影响。

捕获为 best-effort：摘录失败绝不破坏业务请求或审计行本身。中间件经缓冲读取请求体后倒回，下游模型绑定观察到的是未动过的流。

### 哪些请求产生审计行

并非每个请求都落行——抑制纪律是刻意的噪声控制：

| 请求形态 | 落行? |
| --- | --- |
| 失败（异常、4xx/5xx） | 总是 |
| 捕获到实体变更，或声明了 `SetBusiness` 语义 | 总是 |
| 无证据成功，GET | 仅 `AuditGetRequests` 开启时 |
| 无证据成功，非 GET | 从不——除非端点显式声明 |

最后一行是 RPC 逃生门。抑制的前提是"非 GET 意味着变更意图"；RPC 风格宿主打破这个前提——`POST /export`、`POST /trigger-x` 是操作，其证据不在 EF 追踪器里。此类端点声明式获得覆盖：

```csharp
// controller action
[AuditRowRequired]
public async Task<IActionResult> Export() { ... }

// minimal API
app.MapPost("/api/search", Handler).RequireAuditRow();
```

`ExcludedPathPrefixes` 是噪声控制的另一端：命中前缀的路径不捕获、不落行——健康探针与指标抓取不是取证证据。被排除路径上 scope 仍会初始化，端点辅助代码调 scope 方法不会撞悬崖；即便如此，业务前缀的配置仍需审慎。

审计行记录请求事实而非异常原文——`FailureCode` 是类别码（`Http500`），刻意不是堆栈。审计不是错误日志；经共享 `TraceId` 与链路追踪对接。查询走 `AuditLogQueryService`——记住租户 fail-closed 姿态：无 ambient 租户时跨租户读取需要显式 `IncludeAllTenants` opt-in。

`UsePubSoftCorrelationId` 解析入站 `traceparent`（trace id **与**调用方 span id），在响应头回显，并向非 HTTP 流发布 ambient 兜底三元组。`CorrelationPropagationHandler` 出站 HTTP 盖 `00-{traceId}-{spanId}-{flags}`，取自 `Activity.Current`（ASP.NET server span）——下游 `psid` 始终指向本服务真实发出的 span；ambient 三元组只在无 W3C activity 时兜底。配合 `PubSoft.Tracing` 可持久化这些 id join 的 span doc。

## 签名客户端凭证

`ClientCredentialOptions.ClientAssertionHeader`（默认 `X-Client-Assertion`）存在时，评估走 bearer-assertion 模式——优先级高于签名与明文两种模式。注册的 `IClientAssertionVerifier` 收到 `(clientId, assertion)`；未注册时携带该头的请求一律 401 fail-closed。`AddPubSoftJwtClientAssertionVerifier` 接入内置 RS256 `private_key_jwt` 校验：`iss`=`sub`=client id、精确 `Audience`、寿命有界（≤15 分钟）、`jti` 经 `INonceStore` 防重放（默认进程内实现——多实例部署须注册共享 store）。客户端公钥经宿主的 `IClientAssertionKeyProvider` 解析；注册表只存公钥，泄露也无法伪造凭证。assertion 是 bearer 凭证——不绑请求体，必须 TLS。附加 assertion claim 是 verifier 不理解的认证输入——一律忽略，不会变成客户端自我断言的 machine-principal 属性。

`ClientCredentialOptions.SignatureHeader`（默认 `X-Signature`）存在时，评估交给宿主注册的 `IClientSignatureVerifier`——委托收到 `ClientSignatureRequest`（clientId、signature、timestamp、nonce、method、path、query、body 流），签名协议完全由宿主定义。未注册 verifier 时签名请求一律 401 fail-closed；无签名头仍走明文 `IClientCredentialVerifier`（未注册则 403）。

## HMAC 请求验证

注册 secret resolver 与 HMAC 验证，中间件置于受保护端点前：

```csharp
services.AddScoped<IAppSecretResolver, SecretManagerAppSecretResolver>();
services.AddPubSoftHmacValidation(
    options =>
    {
        options.RequireBodyHash = true;
        options.MaximumBodyBytes = 1_048_576;
        options.ExcludedPathPrefixes = ["/health"];
    },
    signature => signature.MaxTimestampSkewSeconds = 300);

app.UsePubSoftHmacValidation();
```

请求携带 `X-App-Id`、`X-Signature`、`X-Timestamp`、`X-Nonce` 各一。HMAC-SHA256 签名按换行覆盖 HTTP 方法、`Request.Path` 拼接原始 `Request.QueryString`（含前导 `?`，无 query 时为空）、时间戳、nonce 与可选的小写 SHA-256 body 哈希。客户端必须按实际发送的 query 原样入签——代理或客户端重排、重编码或改变分隔符都会改变签名串导致验签失败。中间件拒绝缺失/歧义 header、无效签名、过期时间戳与 nonce 重放。body 哈希会缓冲请求并强制 `MaximumBodyBytes`（默认 1 MiB、上限 16 MiB），随后为下游 rewind。

`AddPubSoftHmacValidation` 默认 `MemoryNonceStore`——只防单进程内重放；多实例生产部署需要经评审的原子共享 `INonceStore`；secret 解析须用批准的 secret manager。排除路径绕过签名验证——列表保持窄而显式。secret 解析不可用时中间件返回 503，不暴露密钥。

## Forwarded Headers

`RemoteIpAddress` 是全栈唯一的客户端 IP 权威来源，任何组件不得自行读原始 `X-Forwarded-For`。反代部署下，在所有 IP 消费方之前插一次 forwarded-header 处理：

```csharp
app.UsePubSoftForwardedHeaders(options =>
{
    // 默认：仅信平台默认（loopback peer）。
    // 后端直连可达时钉死代理 peer 集合：
    // options.KnownProxies.Add("10.0.0.1");
    // options.KnownNetworks.Add("172.16.0.0/12");
    // 只发 X-Real-IP 的代理（无 X-Forwarded-For）：
    // options.RealIp = true;
    // 仅当 socket 只能被代理触达（回环端口 / 私网段）：
    // options.TrustAnyProxy = true;
});
app.UsePubSoftRateLimiting();
```

直连可达的后端开 `TrustAnyProxy` = 任意客户端可伪造源 IP（限流绕过 + 审计投毒）。`RealIp = true` 在没有 `X-Forwarded-For` 且 socket peer 可信时采纳 `X-Real-IP`——默认关闭，且 `AddPubSoftForwardedHeaders` 会直接拒绝（平台 `ForwardedHeadersOptions` 表达不了）。`KnownProxies`/`KnownNetworks` 里格式非法的条目在启动期抛错而非静默丢弃。`AddPubSoftForwardedHeaders` 是服务侧等价件（注册 `ForwardedHeadersOptions`，供自行 `UseForwardedHeaders()` 的宿主用）。`ProxyDeploymentDiagnostics.HasUnprocessedForwardedHeaders` 运行时检测该错配（私网 socket peer + 公网宣告客户端）：两个限流中间件都会输出一次性告警并点名缺失的调用。

## IP 限流与健康端点

限流适配器是有界、进程内滑动窗口限流器，只按规范化 `HttpContext.Connection.RemoteIpAddress` 分键：

```csharp
services.AddPubSoftRateLimiting(options =>
{
    options.RequestsPerWindow = 100;
    options.WindowSize = TimeSpan.FromMinutes(1);
    options.MaxIdentifiers = 100_000;
});

app.UseForwardedHeaders(); // 配置可信代理/网络的 ForwardedHeadersOptions
app.UsePubSoftRateLimiting();
```

它不自行读 `X-Forwarded-For`——限流前须先为可信代理配置 forwarded-header 处理。`IpNormalizer.GetRemoteIp` 遵守同一规则：只规范化已经处理过的 `Connection.RemoteIpAddress`，绝不自行解释原始转发头。缺 remote IP 与标识符容量耗尽均 fail closed。滑动窗口加权近似会让前一帧用量按比例衰减，而不是在边界突然归零形成突发窗口。限流器非集群配额；此适配器目前拒绝 user-ID 模式。

按路由配额可注册一个或多个命名策略并换用策略中间件：

```csharp
services.AddPubSoftRateLimitPolicy(options =>
{
    options.Name = "login-failures";
    options.RequestsPerWindow = 10;
    options.WindowSize = TimeSpan.FromMinutes(5);
    options.CountFailuresOnly = true;
    options.AppliesTo = context => context.Request.Path.StartsWithSegments("/api/login");
    options.IdentifierSelector = context =>
        IpNormalizer.Normalize(context.Connection.RemoteIpAddress?.ToString());
});

app.UsePubSoftRateLimitPolicies();
```

多策略命中同一请求时叠加生效。默认标识符为规范化 transport remote IP；自定义 selector 是宿主代码，必须用可信身份或经代理处理的值——绝不用未校验的 forwarded/client header。仅计失败策略在端点前检查已有计数、在下游管线返回或抛出时记录响应——同时并发在飞的失败可能在计数提交前全部通过，这是滥用节流而非严格并发限制。两种中间件变体均为进程内；集群级强制用经评审的分布式配额 provider。路由类别与哪些 4xx/5xx、404 或认证失败计数由宿主定义——`IsFailureResponse` 接收 `(HttpContext, statusCode)`，谓词可排除例如"已带凭证请求的 401"。

`AddPubSoftGatewayRateLimiting(configuration)` 为前置网关拓扑预置一组叠加策略——login/validate/OAuth 桶、仅计失败计数器、404 限流与默认按端点配额——并重写转发头信任面。`X-Client-Id`（或 `Basic` 认证用户名）是未认证输入，因此客户端身份分区做了两层加固：单 IP 的 clientId 基数上限（`ClientIdWindowSeconds` 窗口内 `MaxClientIdsPerIp` 个；超额请求退化按 IP 入桶）与无条件按 IP 的聚合上限（`ValidatePerIpPermitLimit`、`OAuthPerIpPermitLimit`）——无论声称多少 clientId，单地址总请求量有界。配置 `TrustedProxies`/`TrustedNetworks` 后仅列出的对端可供给转发头（非法条目启动期报错，`ForwardLimit` 可限制链长）；两者皆空时信任任意 peer——仅当后端 socket 只能经可信网关到达才安全。与其他限流器一样为进程内实现，非集群级配额。

429 拒绝体默认 `{"error":"rate_limit_exceeded"}`；有 API 错误信封约定的宿主可为两个中间件统一覆写：

```csharp
services.AddPubSoftRateLimitRejection(context =>
    context.Response.WriteAsJsonAsync(new { code = 429, message = "rate limit exceeded" }));
```

聚合健康检查：注册 `PubSoft.Monitoring` 检查与聚合器，再显式 `app.MapPubSoftHealthEndpoint()`——只返回总体状态（`Unhealthy` 503；`Healthy`/`Degraded` 200）。按需加端点授权与限流。

## 仅开发环境 Controller

`AddPubSoftDevelopmentOnlyControllerConvention(environment)` 为 opt-in MVC 约定。标 `[DevelopmentOnly]` 的 controller 在非 Development 环境被摘除路由。它不是授权替代品——不用于保护非 controller 端点或替代访问控制。

## MVC 权限授权

加 controllers 后显式注册 MVC filter：

```csharp
services.AddControllers().AddPubSoftPermissionAuthorization();
```

全局 filter 只执行 controller/action 上显式的 `[RequirePermission]`/`[RequireCustomPermission]`/`[RequireExtPermission]` 元数据；每条要求都须通过，未标注 action 不受影响。无解析 subject 返回 401；租户 context 不匹配或缺授权返回 403。宿主须注册可信 subject accessor、租户上下文、权限定义与 grant provider。`PermissionExemptAttribute`/`IAllowAnonymous` 优先于同端点要求元数据。除此之外不实现角色/管理员 bypass 或通用 `[AllowAnonymous]` 策略——组合策略前在宿主决定这些语义。

## 机器凭证

`[RequireClientCredential]` 标记接受服务间凭证的端点，经 `X-Client-Id`/`X-Client-Secret` header。宿主注册 `IClientCredentialVerifier` 解析并校验（凭证存储完全宿主定义）。成功时 filter 挂机器 principal（`client_id` + `caller_type` claim + verifier 提供的 claim）、把已验证 client ID 存入 `PubSoft.ClientCredential.ClientId`，verifier 返回租户时建立 ambient 租户 scope。缺失/无效凭证返回无差别 401；标注端点未注册 verifier 时 fail-closed 403。设 `RequireClientCredentialAttribute.AllowAuthenticatedUser` 可同时放行已认证 principal（默认仅机器凭证）。

```csharp
services.AddSingleton<IClientCredentialVerifier, MyClientVerifier>();
services.AddControllers().AddPubSoftClientCredentialAuthorization();  // MVC
// 或 minimal API：endpoint.AddPubSoftClientCredential()
```

header 名与 claim 类型经 `ClientCredentialOptions` 可配。租户 scope 包裹端点执行并在之后还原。

### 远程校验

凭证注册表在其他服务时，用 `AddPubSoftRemoteClientCredentialVerifier` 经 HTTP 转发凭证对，替代本地存储解析：

```csharp
services.AddPubSoftRemoteClientCredentialVerifier(options =>
    options.Endpoint = new Uri("https://registry.example/validate-secret"));
```

线上契约：`POST { "clientId", "clientSecret" }`；2xx 返回 `{ "success": true, "clientId", "tenantId"?, "claims"? }` 即验证通过。任何非 2xx、畸形载荷、超时（上限 15 秒）或传输错误一律 fail-closed。端点必须 https——loopback 明文仅限开发，其他明文须 `AllowInsecureEndpoint`。`CacheMinutes`（0–60，默认关）按凭证缓存正结果。开启后，失败结果取 `NegativeCacheSeconds`（0–3600，默认 60 秒）与正结果 TTL 的较小值；置 0 可在继续缓存正结果的同时禁用负结果缓存。启用任一缓存后，注册表侧吊销/轮换或故障恢复的传播延迟取决于对应 TTL。secret 仍要上线送达远端——优先用签名/assertion 模式；本件用于把各服务收敛到单一凭证真相源。

## 二进制完整性探针

按 PubSoft 签名编译的中间层包，在消费进程经 NuGet nearest-wins 提升 PubSoft 后可能
静默失配：编译器看不见不兼容，故障只在 JIT 时以 `MissingMethodException` 在请求
路径深处出现。`ProbeBinaryIntegrity` 在启动期对关键契约背后的实现方法强制 JIT，
把故障提前到部署时刻：

```csharp
// 构建 host 之后、接收流量之前：
app.Services.ProbeBinaryIntegrity(typeof(IOutboxPublisher), typeof(IJobExecutor));
```

失配时抛出 `BinaryIntegrityException`，列出所有编译失败的实现——断裂的中间层在
staging 即部署失败，而不是在生产退化为每请求 warning。开放泛型方法无实例化无法
强制编译、会被跳过；探针只覆盖显式传入的契约——显式 opt-in，未注册的契约为空操作。

## 控制器激活检查

控制器不在服务注册表内，`ValidateOnBuild` 永远触达不到它们的构造依赖——注册缺失
只在端点首次被命中时才暴露，冷门端点甚至永不暴露。与启动校验器一并注册激活检查，
启动时每个控制器在校验作用域内激活一次：

```csharp
builder.Services.AddPubSoftStartupValidation();
builder.Services.AddPubSoftControllerActivationCheck();
```

依赖缺失即中止启动并指名控制器与未解析类型。构造器必须保持无副作用——启动时会
执行一次。未注册 MVC 的宿主为空操作。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.AspNetCore.Builder`: `CorrelationIdMiddlewareExtensions` `DevelopmentOnlyEndpointRouteBuilderExtensions` `ExceptionHandlingMiddlewareExtensions` `HealthEndpointRouteBuilderExtensions` `MemberScopeMiddlewareExtensions` `PermissionEndpointFilterExtensions` `PubSoftModuleAspNetCoreExtensions` `SecurityHeadersMiddlewareExtensions` `StartupDiagnosticsRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `AuditActorServiceCollectionExtensions` `AuditMiddlewareExtensions` `ClientAssertionServiceCollectionExtensions` `ClientCredentialAuthorizationExtensions` `ControllerActivationServiceCollectionExtensions` `DevelopmentOnlyControllerConventionExtensions` `EncryptionDiagnosticsServiceCollectionExtensions` `GatewayRateLimitingExtensions` `HmacValidationServiceCollectionExtensions` `PermissionAuthorizationServiceCollectionExtensions` `PermissionMvcAuthorizationExtensions` `PrincipalSnapshotServiceCollectionExtensions` `PubSoftForwardedHeadersExtensions` `PubSoftRateLimitPolicyExtensions` `PubSoftRateLimitRejectionExtensions` `PubSoftRateLimitingExtensions` `PubSoftRequestSaveChangesExtensions` `PubSoftSecurityExtensions` `RemoteClientCredentialServiceCollectionExtensions` `ServiceDefaultsExtensions` `TenantContextServiceCollectionExtensions`
- `PubSoft.AspNetCore`: `AuditEndpointConventionExtensions` `AuditMiddleware` `AuditMiddlewareOptions` `AuditRowRequiredAttribute` `BinaryIntegrityException` `BinaryIntegrityProbe` `BinaryIntegrityProbeServiceCollectionExtensions` `CorrelationAmbient` `CorrelationIdMiddleware` `CorrelationIdOptions` `CorrelationPropagationHandler` `DevSurfaceGuard` `DevelopmentOnlyAttribute` `DevelopmentOnlyControllerConvention` `EncryptionDiagnosticsOptions` `EncryptionStartupDiagnostics` `ExceptionHandlingMiddleware` `GatewayRateLimitOptions` `GlobalExceptionHandler` `GlobalExceptionHandlerOptions` `HmacValidationMiddleware` `HmacValidationOptions` `HttpContextTenantContext` `HttpContextTenantOptions` `IAppSecretResolver` `IpNormalizer` `MemberScopeMiddleware` `NonceStoreStartupDiagnostics` `ProxyDeploymentDiagnostics` `PubSoftApplicationService` `PubSoftController` `PubSoftControllerBase` `PubSoftForwardedHeadersOptions` `PubSoftRateLimitPolicy` `PubSoftRateLimitPolicyMiddleware` `PubSoftRateLimitPolicyOptions` `PubSoftRateLimitRejection` `PubSoftRateLimitingMiddleware` `PubSoftRequestSaveChanges` `PubSoftRequestSaveChangesMiddleware` `SecurityHeadersMiddleware` `SecurityHeadersOptions` `WebModuleContext` `WebModuleContextExtensions`
- `PubSoft.AspNetCore.Authentication`: `ClientAssertionOptions` `ClientCredentialEndpointFilter` `ClientCredentialMvcAuthorizationFilter` `ClientCredentialOptions` `ClientCredentialVerificationResult` `ClientSignatureRequest` `IClientAssertionVerifier` `IClientCredentialVerifier` `IClientSignatureVerifier` `JwtClientAssertionVerifier` `RemoteClientCredentialOptions` `RemoteClientCredentialVerifier` `RequireClientCredentialAttribute`
- `PubSoft.AspNetCore.Authorization`: `PermissionEndpointFilter` `PermissionMvcAuthorizationFilter`
## 验证

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~ExceptionHandlingMiddlewareTests
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~RateLimitingMiddlewareTests
bash scripts/verify-package-consumer.sh
```
