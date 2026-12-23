---
purpose: PubSoft.Authentication.Jwt.AspNetCore 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-11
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

## 边界

两类密钥源按 scheme 互斥：**非对称**（静态 JWKS 或 OIDC metadata——默认 RS256、`kid` 与算法精确匹配、拒绝 JWK 私钥/对称密钥参数与未定义扩展成员；ML-DSA AKP 密钥须显式配置 `AllowedAsymmetricAlgorithms`）与**对称**（`SymmetricKey`——仅 HS256、最小 256-bit、可选 `SymmetricKeyId` 强制校验共享密钥签发方）。两种模式均无算法回退。直接传入的 `RsaSecurityKey` 候选必须能导出有效公钥半部；可成功导出私钥字段的一律拒绝。由于 .NET 在私钥导出抛错时无法可靠区分"纯公钥对象"与"私钥不可导出的 provider key"，签发方/metadata 管道仍必须发布纯公钥材料，而不能只依赖这道防御性过滤。适配器只验证 token——subject 解析、租户解释与权限检查是独立宿主层。完整参考见 [PubSoft.Authentication.Jwt](../../security/PubSoft.Authentication.Jwt/README.zh-CN.md)。

注册还会贡献 startup diagnostics：`jwt-asymmetric-algorithms` 记录精确非对称白名单；启用 ML-DSA 时，`jwt-mldsa-platform` 报告运行时 `MLDsa.IsSupported` 探测结果。Dual AuthServer 注册会贡献对应的 `jwt-authserver-algorithms` 与 `jwt-authserver-mldsa-platform` 条目；只有宿主显式选择 `AllowUnvalidatedAudience` 时，`jwt-authserver-audience` 才输出警告。平台条目为 rollout/rollback 验证提供正向证据；平台不支持的 ML-DSA 配置仍在注册期 fail-closed。

## Dual JWT（本地 HS256 + 远端 AuthServer JWKS）

`AddPubSoftDualJwtAuthentication(configuration)` 注册第二组 scheme：`alg` 头命中 AuthServer 白名单的 bearer token 转发到 `AuthServerJwks`，其余按本地 `Jwt:` 配置验证。

| 节 | 键 | 行为 |
|---|---|---|
| `Jwt:` | `Issuer`、`Audience`、`SecretKey` | 本地 HS256 bearer——issuer/audience/有效期/密钥全校验，算法固定 HS256 |
| `AuthServer:` | `Issuer`、`JwksUri`、`Audience`、`AllowUnvalidatedAudience`、`CacheMinutes`、`FetchTimeoutSeconds`、`FailureCacheSeconds`、`AllowInsecureJwksUri`、`AllowedAlgorithms` | 远端 JWKS 的 `AuthServerJwks` scheme——默认 RS256；ML-DSA 只在显式列入白名单时启用 |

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

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.AspNetCore.Builder`: `JwksEndpointRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `DualJwtAuthenticationExtensions` `JwtBearerAuthenticationExtensions`
- `PubSoft.Authentication.Jwt.AspNetCore`: `DualJwtOptions` `JwksKeyProvider` `JwksOptions` `JwtPostureStartupDiagnostics` `PubSoftJwtBearerOptions`
