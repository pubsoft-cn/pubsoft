---
purpose: PubSoft.Tokens 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.Tokens

[English](README.md) | **简体中文**

`PubSoft.Tokens` 经 `HttpClient` 获取服务 token、经 `ICache` 缓存，并可注入到具名 API client。不决定调用方身份到服务凭证的映射，不判定 API 操作是否可安全重放。

## 注册

注册 `ICache` 实现与一个或多个具名凭证。示例使用进程内缓存，适合开发或单进程；生产宿主应注册经批准的缓存并从 secret manager 加载端点凭证，而非源码管控的配置。

```csharp
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Tokens;

services.AddPubSoftMemoryCache();
services.AddPubSoftTokens(options =>
{
    options.Credentials["billing-api-v1"] = new TokenCredential
    {
        Url = tokenEndpoint,
        Method = "POST",
        Body = JsonSerializer.Serialize(new
        {
            grant_type = "client_credentials",
            client_id = clientId,
            client_secret = clientSecret
        }),
        TokenPath = "access_token",
        ExpiryPath = "expires_in",
        Expiry = TimeSpan.FromMinutes(10),
        RefreshBefore = TimeSpan.FromMinutes(1),
        Timeout = TimeSpan.FromSeconds(5)
    };
});

services.AddHttpClient("billing-api")
    .AddTokenHandler("billing-api-v1");
```

POST body 以 JSON 发送。`TokenPath`/`ExpiryPath` 为点分 JSON 路径；动态过期按秒读取且不超出配置的 `Expiry`。token 端点调用有独立 `Timeout`。凭据发往 `Url`，故非 loopback 的 `http` 端点在 options 校验期即被拒绝；loopback 为本地开发豁免，确需例外的端点可逐凭据 `AllowInsecureUrl` 显式放行。凭证与 token 响应不进日志，URL user-info/query 不放密钥。provider 只记录固定失败事件/状态码，不附 transport/JSON 异常——异常细节可能含端点 URI 或响应派生数据。

需要调用方自身认证的 token 端点（client assertion、注册表特定头）由 `TokenCredential.ConfigureRequest` 覆盖——可选钩子，在 `Headers` 应用后、发送前执行。该钩子需编程设置（配置绑定无法生成委托）；`private_key_jwt` 形态认证在钩子内用 `PubSoft.Authentication.Jwt` 的 `ClientAssertion.Sign` 签发。

宿主须先注册 `ICache` 再解析 token provider。`AddTokenHandler` 的依赖在首个请求才解析——handler 已登记 `StartupCheck`，宿主启用 `AddPubSoftStartupValidation`（`PubSoft.DependencyInjection`）后，`ITokenProvider` 缺失会在启动期即报而非首个请求。缓存键由 credential key 派生，与 URL 或 client 身份无关。每个应用/缓存命名空间用不同的 credential key；更换某 key 代表的身份时，版本化该 key 或移除旧缓存 token。每个 provider 进程内单独 single-flight；注册 `IDistributedLock` 后还会协调多实例刷新，见下文。token 客户端默认不跟随重定向，3xx 会 fail-closed 返回，而不会转发携带凭证的请求；宿主替换 primary handler 时必须保留此策略。

已选凭证但取不到非空 token 时，`TokenDelegatingHandler` 抛 `HttpRequestException`、不发出受保护请求；完全未选凭证时原样放行——依赖认证才能工作的端点不要依赖该行为。

## 配置驱动注册

`AddPubSoftTokens(configuration)`（默认节名 `Tokens`）从配置绑定全部接线——替代手工构造 credential 字面量的一行式形态：

```jsonc
{
  "Tokens": {
    "Credentials": {
      "billing-api-v1": {
        "Url": "https://identity.example.com/oauth/token",
        "Method": "POST",
        "Headers": { "X-Client-Id": "client-a", "X-Client-Secret": "…" },
        "Body": "grant_type=client_credentials",
        "TokenPath": "access_token",
        "ExpiryPath": "expires_in",
        "RefreshBefore": "00:01:00",
        "Timeout": "00:00:05"
      }
    },
    "Handler": { "DefaultCredentialKey": "billing-api-v1" }
  }
}
```

```csharp
services.AddPubSoftTokens(configuration);   // 自定义节名用 (configuration, "Identity")
```

装配期即 fail-closed——而非首个请求时——以下情形注册直接抛错：节内零凭证、`Handler:DefaultCredentialKey` 指向不存在的凭证、显式配置的值不可解析（畸形 `Timeout` 是误配不是默认值）。端点可达性是运行期议题，本包**无回退语义**：端点拒绝或不可达即取币失败；需要自签迁移姿态的宿主在自己的组装根显式选择该注册——库永不静默替换信任模型。`TokenCredential.ConfigureRequest`（client assertion 等签名式调用方认证）保持仅编程接口，因为配置无法产出委托；需要它的宿主对该凭证保留编程注册。绑定使用逐属性显式读取——不引用反射配置 binder，包保持 AOT 安全。密钥仍属密钥管理器而非源码受控配置；配置驱动改变的是*接线住处*，不是密钥应处的位置。

## 逐请求覆盖

凭证与 header 设置可在单个请求上覆盖：

```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "/invoices")
    .SetTokenCredentialKey("billing-api-v1")
    .SetTokenHeaderName("Authorization")
    .SetTokenHeaderPrefix("Bearer ");
```

未显式 opt-in 时 401 响应直接返回，不做 token 刷新/重放。确认端点可安全重复的操作上可 opt-in：

```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "/invoices")
    .EnableTokenUnauthorizedRetry();
```

handler 使缓存 token 失效并至多重试一次。opt-in 时把请求体缓冲进内存以支持重放——仅用于应用语义幂等的操作，可重放请求体保持有界。刷新失败则返回原 401，不发第二次请求。

## 分布式刷新协调

single-flight 刷新默认进程级。容器注册 `IDistributedLock` 后（Redis 缓存包注册 `RedisDistributedLock`），`HttpTokenProvider` 会跨实例协调刷新：胜出实例持锁直到端点抓取与缓存写入完成，竞争者随后读取胜者写入的缓存。等满租约仍无新令牌的竞争者 fail-closed 返回 null，而非重复抓取。未注册分布式锁时，各进程独立刷新。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `TokenServiceCollectionExtensions`
- `PubSoft.Tokens`: `HttpTokenProvider` `ITokenProvider` `MachineTokenCredential` `MachineTokenOptions` `MachineTokenProvider` `TokenCredential` `TokenDelegatingHandler` `TokenHandlerOptions` `TokenManagerOptions` `TokenRequestOptions`

## 验证

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~TokenTests
bash scripts/verify-package-consumer.sh
```

测试覆盖 token 缓存、动态过期、单进程并发刷新、进程内分布式锁协调多 provider、拒绝重定向、端点超时/取消、缺 token fail-closed、端点异常日志脱敏与请求级 401 opt-in。不验证生产 secret manager、共享缓存隔离、真实 Redis/多进程锁行为或端点幂等。

## 自签机器令牌

`MachineTokenProvider` 本地签发 HS256 access token（走 `PubSoft.Authentication.Jwt`），按 credential key 缓存到 `Lifetime - RefreshBefore`——无外部 STS 场景的标准机到机凭证。token cache 对 distinct key 有固定容量；达到容量后签发仍成功，但新 key 不写入缓存。配合 `TokenDelegatingHandler` 为出站 `HttpClient` 注入 Bearer。

```csharp
// 绑定 Jwt:Issuer / Jwt:Audience / Jwt:SecretKey（SigningKey 别名同样接受），
// 以及可选 KeyId / Lifetime / RefreshBefore / Credentials；启动期校验。
services.AddPubSoftMachineTokens(configuration);
```

issuer/audience 与验证面 `ValidIssuer`/`ValidAudience` 按序数比较（区分大小写）——签发方
与验证方必须读同一份配置值，任一侧都不得硬编码字面量。签名密钥需含 256–1024 bit 密钥材料；
生产密钥走 secret manager，不进源码管控配置。

密钥文本遵循共享配置编码契约（`JwtSigning.ResolveSymmetricKeyBytes`）：`base64:` 前缀将
余下部分按 Base64 解码为密钥材料——全熵二进制密钥的无损形态；裸值即原始 UTF-8 密钥文本
本身。承载验证侧（`PubSoft.Authentication.Jwt.AspNetCore` 的 `Jwt:SecretKey`）解析同一契约，
因此同一逻辑共享密钥可以原样穿透签发与验证两侧——下方示例就是正确接线，不是陷阱。

迁移矩阵、滚动顺序与公开 golden vectors 见 [机器令牌对称密钥迁移](../../../docs/machine-token-key-migration.zh-CN.md)。

不走配置绑定、显式给 options 时：

```csharp
services.AddPubSoftMachineTokens(o =>
{
    o.Issuer = "orders"; o.Audience = "inventory";
    o.SigningKey = configuration["Jwt:SecretKey"]!;
    o.Credentials["inventory"] = new MachineTokenCredential { Claims = { ["caller_type"] = "Machine" } };
});
```
HTTP 提供方与本机签发共存时，经 keyed DI 确定性解析本机签发：`[FromKeyedServices(MachineTokenProvider.ServiceKey)]`（`"machine"`）。

