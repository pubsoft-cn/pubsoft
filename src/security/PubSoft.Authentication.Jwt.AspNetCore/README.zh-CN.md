---
purpose: PubSoft.Authentication.Jwt.AspNetCore 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.Authentication.Jwt.AspNetCore

[English](README.md) | **简体中文**

`JwtBearer` 适配器，验证 `JwtSigning` 或兼容 RS256/ML-DSA 签发方产出的 token。

## 注册

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = "https://identity.example";
        options.Audience = "api";
        options.MetadataAddress = "https://identity.example/.well-known/openid-configuration";
    });
builder.Services.AddAuthorization();
app.UseAuthentication();
app.UseAuthorization();
```

## 关键选项

| 选项 | 默认 | 说明 |
|---|---|---|
| `Issuer` / `Audience` | 必填 | 精确匹配验证 |
| `JwksJson` | — | 静态公钥 JWKS（≤256 KiB、1–64 把唯一 RSA/AKP 公钥） |
| `MetadataAddress` | — | OIDC discovery 端点；与 `JwksJson`/`SymmetricKey` 互斥 |
| `SymmetricKey` | — | 原始字节，最小 256-bit；共享密钥签发方用 HS256 模式；与其他两种密钥源互斥 |
| `SymmetricKeyId` | — | 可选 `kid` 强制校验；缺省则单钥放行 |
| `RequireHttpsMetadata` | `true` | HTTP metadata 仅限隔离开发环境 |
| `BackchannelTimeout` | 15 秒 | 上限 2 分钟；远程拉取走 JwtBearer 缓存 + 未知 kid 刷新 |
| `ClockSkew` | 5 秒 | 可配 0–5 分钟 |
| `NameClaimType` / `RoleClaimType` | `sub` / `role` | 其余不做 claim 重映射 |
| `AllowedAsymmetricAlgorithms` | `[RS256]` | 非对称算法精确白名单；迁移期须显式加入 ML-DSA（例如 `RS256` + `ML-DSA-65`） |
| `CheckDenylist` | `false` | opt-in 吊销检查：每个验签通过的请求对原始 token 取 SHA-256 查已注册的 `ITokenDenylist`（`PubSoft.Security`）；要求 denylist 在 `AddPubSoftJwtBearer` **之前**注册——注册期与请求期 denylist 不可达均 fail-closed |
| `DenylistCheckJti` | `false` | 配合 `CheckDenylist`：同时把每个原始 `jti` claim 值作为拒绝名单键检查——按签发次吊销 |
| `DenylistSubjectClaimType` / `DenylistSubjectKeyPrefix` | `""` / `sub:` | 配合 `CheckDenylist`：claim 类型非空时对该精确线上 claim 的每个值检查 `前缀 + 值`——全主体永久禁令吊销（deny 一次 `sub:42`，该主体连从未见过的 token 也失败——deny 后的重新登录同样死；改密类场景用 `CheckRevocationEpoch`）；claim 派生键只会给出示者本人追加拒绝、永不授予访问 |
| `CheckRevocationEpoch` | `false` | opt-in 会话吊销：同一派生主体键查已注册的 `ISubjectRevocationEpochStore`，`iat` 不晚于纪元的 token 被拒——改密/禁用/全端登出语义，纪元后重新登录存活；要求配置 `DenylistSubjectClaimType` 且纪元 store 已注册——注册期与请求期均 fail-closed |

## 边界

两类密钥源按 scheme 互斥：**非对称**（静态 JWKS 或 OIDC metadata——默认 RS256、`kid` 与算法精确匹配、拒绝 JWK 私钥/对称密钥参数与未定义扩展成员；ML-DSA AKP 密钥须显式配置 `AllowedAsymmetricAlgorithms`）与**对称**（`SymmetricKey`——仅 HS256、最小 256-bit、可选 `SymmetricKeyId` 强制校验共享密钥签发方）。两种模式均无算法回退。直接传入的 `RsaSecurityKey` 候选必须能导出有效公钥半部；可成功导出私钥字段的一律拒绝。由于 .NET 在私钥导出抛错时无法可靠区分"纯公钥对象"与"私钥不可导出的 provider key"，签发方/metadata 管道仍必须发布纯公钥材料，而不能只依赖这道防御性过滤。适配器只验证 token——subject 解析、租户解释与权限检查是独立宿主层。完整参考见 [PubSoft.Authentication.Jwt](../../security/PubSoft.Authentication.Jwt/README.zh-CN.md)。

注册还会贡献 startup diagnostics：`jwt-asymmetric-algorithms` 记录精确非对称白名单；启用 ML-DSA 时，`jwt-mldsa-platform` 报告运行时 `MLDsa.IsSupported` 探测结果。Dual AuthServer 注册会贡献对应的 `jwt-authserver-algorithms` 与 `jwt-authserver-mldsa-platform` 条目；只有宿主显式选择 `AllowUnvalidatedAudience` 时，`jwt-authserver-audience` 才输出警告。平台条目为 rollout/rollback 验证提供正向证据；平台不支持的 ML-DSA 配置仍在注册期 fail-closed。

## Dual JWT（本地 HS256 + 远端 AuthServer JWKS）

`AddPubSoftDualJwtAuthentication(configuration)` 注册第二组 scheme：`alg` 头命中 AuthServer 白名单的 bearer token 转发到 `AuthServerJwks`，其余按本地 `Jwt:` 配置验证。

| 节 | 键 | 行为 |
|---|---|---|
| `Jwt:` | `Issuer`、`Audience`、`SecretKey`、`SymmetricKeyId`、`NameClaimType`、`RoleClaimType`、`CheckDenylist`、`DenylistCheckJti`、`DenylistSubjectClaimType`、`DenylistSubjectKeyPrefix`、`CheckRevocationEpoch` | 本地 HS256 bearer——issuer/audience/有效期/密钥全校验，算法固定 HS256 |

`SecretKey` 遵循共享配置编码契约（`JwtSigning.ResolveSymmetricKeyBytes`）：`base64:` 前缀将余下部分按 Base64 解码为密钥材料——全熵二进制密钥的无损形态；裸值即原始 UTF-8 密钥文本本身。机器 token 签发侧（`PubSoft.Tokens`）解析同一契约，因此同一逻辑共享密钥在验证与签发两侧配置完全一致——原样透传就是正确接线。

迁移矩阵、滚动顺序与公开 golden vectors 见 [机器令牌对称密钥迁移](../../../docs/machine-token-key-migration.zh-CN.md)。
| `AuthServer:` | `Issuer`、`JwksUri`、`Audience`、`AllowUnvalidatedAudience`、`CacheMinutes`、`FetchTimeoutSeconds`、`FailureCacheSeconds`、`AllowInsecureJwksUri`、`AllowedAlgorithms`、`NameClaimType`、`RoleClaimType`、`CheckDenylist`、`DenylistCheckJti`、`DenylistSubjectClaimType`、`DenylistSubjectKeyPrefix`、`CheckRevocationEpoch` | 远端 JWKS 的 `AuthServerJwks` scheme——默认 RS256；ML-DSA 只在显式列入白名单时启用 |

- 两个 scheme 都禁用入站 claim 重映射——`sub`、租户与 issuer 自有 claim 全部保持精确线上名，不会在 legacy .NET 长 URI 方言之间来回改写。principal 呈现是精确匹配契约，不是逐 token 的方言推断：`Identity.Name` 只读配置的 `NameClaimType`，`IsInRole`/`[Authorize(Roles=...)]` 只读配置的 `RoleClaimType`（多值 claim——含 JSON 数组——每个元素都算一个角色值）。两者默认沿用 dual 遗留路径的 `name`/`role`——与普通 bearer 默认 `sub` 不同——因为这对 scheme 本来就是 legacy 互通路径。`roles`、`unique_name` 或长 URI 等 claim 会原样保留为数据，但**不**被视为别名：issuer 把应用角色发在 `roles` 下时，必须在该 scheme 显式配置 `RoleClaimType = "roles"`；subject/tenant 解析同样必须配置精确线上 claim 名。`name` 是展示型 claim 而不是稳定身份——账号关联、审计归因、授权决策一律不得拿它当键。
- 本地注册在启动期校验 `Jwt:Issuer`/`Jwt:Audience`——缺失、为空或含控制字符即启动失败，而不是让误配宿主"健康"启动后在运行时对每张本地 token 回无归因的 401。
- `Jwt:SymmetricKeyId` 钉扎共享对称密钥：配置后，header 携带不同 `kid` 的 token 即使签名有效也被拒绝——这是轮换就绪姿态。留空则保持遗留姿态：忽略 header（单钥本无选择歧义），并由 `jwt-local-symmetric-key-id` 启动警告显式声明。两种姿态下无 `kid` header 的 token 都仍解析到这把单钥——钉扎约束的是已声明的 key id，不把 header 变成强制。经 `IClientSigningKeyProvider` 解析的 per-client 密钥仍以 `cid` 为选择输入、`kid` 保持信息性，但无 `cid` 时回退共享密钥同样套用钉扎语义——钉扎是密钥的属性，不是解析路径的属性。钉扎态下的轮换是一套刻意的操作序列，因为单钥解析器无法重叠两钥：(1) 摘掉 `SymmetricKeyId` 重新部署——姿态回落到忽略 kid，启动警告如实声明；(2) 在签发方与全部验证方上把密钥换为新钥材料，再钉上新的 `SymmetricKeyId` 重新部署。第 2 步之前签发的 token 在未钉扎窗口内保持有效，窗口本身通过启动诊断可观测——这是单钥解析的诚实代价。若该窗口不可接受，`IClientSigningKeyProvider` 的按客户端密钥按 `cid` 独立轮换、无此窗口。
- `Jwt:CheckDenylist`/`AuthServer:CheckDenylist` 按 scheme 显式接入吊销：验签通过后，每次请求都会把原始 token 的 SHA-256 哈希（token 本身永不落库）对注册的 `ITokenDenylist` 校验——已吊销但未过期的 token 不再放行。未注册 `ITokenDenylist` 时注册期 fail-closed；运行时解析不到 denylist 同样 fail-closed。该检查的成本是每张验通过 token 一次存储往返——刻意如此，也是它默认关闭的原因。token 哈希只能表达单张吊销；两个 opt-in 键族覆盖更宽语义：`DenylistCheckJti` 检查每个原始 `jti` 值（按签发次吊销）；`DenylistSubjectClaimType` 非空时对该精确线上 claim 的每个值检查 `DenylistSubjectKeyPrefix` + 值（默认前缀 `sub:`）——全主体吊销：deny 一次 `sub:42`，该主体连从未见过的 token 也一并拒绝。键命名空间是调用方自选约定：每个部署选定一套前缀方案并在写入侧与检查侧保持一致。claim 派生键只会给出示者本人追加拒绝、永不授予访问——伪造 claim 值最坏是自拒绝。
- `Jwt:CheckRevocationEpoch`/`AuthServer:CheckRevocationEpoch` 按 scheme 接入会话吊销：验签通过后，经同一 `DenylistSubjectClaimType`/前缀族派生的每个主体键查已注册的 `ISubjectRevocationEpochStore`，`iat` 不晚于纪元的 token 被拒，纪元后的 token——重新登录——放行。这是改密/禁用/全端登出形态；denylist 的主体键是永久禁令，绝不可用于该场景。`CheckRevocationEpoch` 要求配置 `DenylistSubjectClaimType`（纪元复用同一派生键族），未注册 store 时注册期 fail-closed。不带可解析 `iat` 的 token 无法证明自己在纪元之后，凡其主体存在纪元即被拒。`iat` 由铸造侧拥有：`JwtSigning.CreateAccessToken` 恒以 RFC 7519 NumericDate 形状签发。每次写纪元必须配对 refresh 族吊销（`RefreshTokenFamilyService.RevokeSubjectAsync`），否则前纪元 refresh 链持续铸出纪元后 access token，纪元形同虚设。
- `JwksUri` 必须是绝对 https URI，且不得包含 user info 或 fragment；loopback 主机允许用于开发，其他明文端点须 `AllowInsecureJwksUri = true`。配置完整 `.json` 端点或从 base URI 派生 `.well-known/jwks.json` 时都会保留 query string。`CacheMinutes` 必须为正。两者在注册期校验，非法即启动失败。
- 远端 AuthServer JWKS 响应在逐 key 校验前受 256 KiB 与 64 把 key 上限约束；重复 key id fail-closed。调用方取消会被传播而不是转换成 JWKS miss；抓取失败日志会脱敏 query/user-info/fragment。抓取为单飞模式（并发解析合并为一次出站请求），受 `FetchTimeoutSeconds`（默认 10 秒）约束——挂死端点不会一直占用验签线程；失败抓取按 `FailureCacheSeconds`（默认 30 秒，0 关闭）负缓存——负缓存生效期间解析以"无 key"fail-closed，不会逐 token 回源放大故障。抓取失败与真实空 key 集刻意以同样方式解析，因此端点健康告警应基于 `pubsoft.authentication.jwt.jwks.fetch_failures` 计数器（meter `PubSoft.Authentication.Jwt.AspNetCore`）或脱敏警告日志，而不是解析结果。
- 分流使用已签名 JWT header 的 `alg`：命中配置的非对称 AuthServer 算法即进入远端 JWKS scheme，其余留在本地对称 scheme；HS256 绝不作为非对称路径回退。
- 已解析 key 的有效期跟随 JWKS 集合的 `CacheMinutes` TTL——缓存集合过期后，JWKS 中已消失的 `kid` 签发的 token 会被拒绝。空 JWKS 响应同样按 TTL 缓存——移除响应保持生效，且空集合不会逐 token 回源。
- `AuthServer:` 的 `Audience` 必填，scheme 精确校验。唯一例外是显式危险 opt-in `AuthServer:AllowUnvalidatedAudience = true`：它会关闭 `aud` 校验，同时也会接受 issuer 为其他 API 签发的 token。
- `JwksKeyProvider` 在创建 `JwtBearerOptions` 时经宿主容器解析。它持有 `IHttpClientFactory` 而非被 singleton 固定的单个 `HttpClient`，仅在缓存 miss 时创建命名 `JwksKeyProvider` 客户端——DNS/handler 轮换遵循 factory 生命周期。

## 托管 JWKS 端点

签发方宿主一行映射即可发布 key ring 的公钥参数：

```csharp
builder.Services.AddPubSoftJwtIssuerKeyRing(builder.Configuration);
var app = builder.Build();
app.MapPubSoftJwks(); // 服务 GET /.well-known/jwks.json
```

文档在映射时序列化一次——密钥轮换在 ring 配置重新部署后生效。未注册 `IJwtIssuerKeyRing` 时映射在启动期抛错。映射还会输出一条启动日志，列出公钥数量与去重后的已发布算法，使 AKP rollout 可见且不暴露密钥材料。端点设计上匿名可达，且绝不输出 JWK 私钥参数。`cacheMaxAgeSeconds`（默认 60，范围 0–86400）设置响应 `Cache-Control` max-age；保持足够短以便消费方及时感知轮换。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.AspNetCore.Builder`: `JwksEndpointRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `DualJwtAuthenticationExtensions` `JwtBearerAuthenticationExtensions`
- `PubSoft.Authentication.Jwt.AspNetCore`: `DualJwtOptions` `JwksKeyProvider` `JwksOptions` `JwtPostureStartupDiagnostics` `PubSoftJwtBearerOptions`
