---
purpose: PubSoft.Authentication.Jwt 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-25
---

# PubSoft.Authentication.Jwt

[English](README.md) | **简体中文**

`PubSoft.Authentication.Jwt.AspNetCore` 验证可信身份提供方签发的 bearer token。不签发 token、不存储签名密钥、不把身份映射为应用用户、不选择租户、不定义授权策略。

## 静态公钥 JWKS

宿主把签发方公钥以配置部署时用此模式。issuer/audience 按环境配置；私钥只属于签发方。

```csharp
using Microsoft.AspNetCore.Authentication.JwtBearer;

var issuer = builder.Configuration["Authentication:Issuer"]
    ?? throw new InvalidOperationException("Authentication:Issuer is required.");
var audience = builder.Configuration["Authentication:Audience"]
    ?? throw new InvalidOperationException("Authentication:Audience is required.");
var publicJwks = builder.Configuration["Authentication:PublicJwks"]
    ?? throw new InvalidOperationException("Authentication:PublicJwks is required.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = issuer;
        options.Audience = audience;
        options.JwksJson = publicJwks;
    });
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
```

## 远程 OIDC Metadata

签发方暴露 OIDC discovery 文档时，改用 metadata 地址——适配器复用 JwtBearer configuration manager 的缓存与未知 kid 刷新：

```csharp
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = issuer;
        options.Audience = audience;
        options.MetadataAddress = "https://identity.example/.well-known/openid-configuration";
        options.BackchannelTimeout = TimeSpan.FromSeconds(15);
    });
```

远程 metadata 默认要求 HTTPS；关闭 `RequireHttpsMetadata` 允许 HTTP metadata，仅限隔离开发环境。metadata 拉取使用 JwtBearer configuration manager（含缓存与未知 kid 刷新）。确保宿主网络策略只允许目标身份提供方端点。

## 本地签发与验证

`PubSoft.Authentication.Jwt` 还提供独立于 bearer 适配器的签发侧原语：

```csharp
// 非对称（默认 RS256）
using var key = JwtSigning.CreateRsaKey("key-1");
var token = JwtSigning.CreateAccessToken(key, issuer, audience, claims, TimeSpan.FromMinutes(30));
var parsed = JwtSigning.ValidateAccessToken(token, issuer, audience, key);
var jwks = JwtSigning.ExportJwks(key);

// 显式抗量子 opt-in（ML-DSA-65 / AKP JWKS）
// using var pqKey = JwtSigning.CreateMlDsaKey("pq-key-1");
// var pqToken = JwtSigning.CreateAccessToken(pqKey, issuer, audience, claims, TimeSpan.FromMinutes(30));
// var pqJwks = JwtSigning.ExportJwks(pqKey);

// 对称（HS256）——显式选择，绝非回退
using var sym = JwtSigning.CreateSymmetricKey("sym-1");
var hsToken = JwtSigning.CreateAccessToken(sym, issuer, audience, claims, TimeSpan.FromMinutes(30));
var hsParsed = JwtSigning.ValidateAccessToken(hsToken, issuer, audience, sym);
// 或按 kid 从密钥集合解析：
// JwtSigning.ValidateAccessToken(hsToken, issuer, audience, keyA, keyB, keyC);
```

`SymmetricSigningKeyMaterial` 要求至少 256-bit 密钥材料（`CreateSymmetricKey` 生成 256–1024-bit 随机密钥；`ImportSymmetricKey` 接受字节或文本）。签名算法由所选密钥材料固定——RSA 只收发 RS256，ML-DSA 只收发其精确 `ML-DSA-44/65/87` 算法，对称材料只收发 HS256——非对称端点不能被降级成 HS256 token，反之亦然。验证强制精确 issuer/audience/有效期/`kid`；无自动算法回退、无密钥轮换猜测。`ValidateAccessToken` 暴露 scalar-claim Profile：payload 含重复 JSON object member 或物化出多值 claim type 时直接拒绝，不再静默折叠取值。共享密钥的派生（master/client 密钥层级）归宿主职责。

`CreateAccessToken` 按原样输出 claim 键名，不套用 legacy .NET outbound claim-type 映射。除非长 URI 方言本身就是既定 token 契约，否则应使用精确线上名（例如 `name` 与 `role`）而不是 `ClaimTypes.*`，并让验证侧与 subject 映射始终对齐同一契约。

### Client Assertion

`ClientAssertion.Sign` 按所供公钥密钥材料的精确算法签发 `private_key_jwt` 形态的非对称 JWT（RS256 或显式选择的 ML-DSA 参数集）（`iss`=`sub`=client id、绑定 audience、唯一 `jti`、寿命 ≤5 分钟），供调用方向校验 assertion 的服务认证。服务端经 `IClientAssertionKeyProvider` 按 clientId 解析**公钥**——注册表只存公钥，泄露也无法伪造 assertion。附加 assertion claim 是客户端自我断言且内置 verifier 不理解的认证输入——一律忽略，绝不复制进 machine principal 当作属性。实现方返回不可变 `ClientAssertionPublicKey` 快照，内含严格校验的 RSA 或 AKP 公钥 JWK（拒绝私钥/对称密钥材料与未定义扩展成员）；verifier 每次验签自行物化并释放密钥对象，边界上无可 dispose 的共享状态。服务端 verifier 见 `PubSoft.AspNetCore`。

`AddPubSoftJwksClientAssertionKeyProvider` 是内置 `IClientAssertionKeyProvider` 实现：宿主注入 `FetchJwks` 委托按 clientId 返回 JWKS 文档（RFC 7517），RSA/AKP 验签公钥按 clientId 缓存（`CacheDuration` 默认 5 分钟），miss 负缓存（`MissCacheDuration` 默认 1 分钟），过期集合不复用——被轮换的公钥必须停止验签。`MaxDocumentBytes`（默认 256 KiB）在 JSON 解析前限制文档 UTF-8 字节数，随后 `MaxKeysPerDocument` 限制密钥导入数量；宿主还应在读取 registry 响应时限制 wire bytes，因为委托返回的是已物化字符串。缓存为不可变公钥参数快照、以私有副本下发（刷新不可能 dispose 使用中的密钥），并受 `MaxCacheEntries`（默认 1024）严格上限约束——写入与淘汰在同一门内进行，并发查找不会超限——探测大量唯一 clientId 不会无限占用内存。抓取/解析失败与真实空 key 集刻意呈现同一个 fail-closed 查找结果；由于 `FetchJwks` 拥有传输层，宿主必须在该委托内发出 registry 可用性日志/指标，而不能从 assertion 拒绝反推端点健康。

### 签发侧 Key Ring

签发 token 的宿主注册配置绑定的 key ring，而不是到处传递密钥材料：

```csharp
builder.Services.AddPubSoftJwtIssuerKeyRing(builder.Configuration);
// Jwt:IssuerKeys:ActiveKeyId = "key-2"
// Jwt:IssuerKeys:Keys:key-1 / Keys:key-2 -> RSA 私钥 PEM
// 可选 ML-DSA 项：
// Jwt:IssuerKeys:MlDsaKeys:pq-1:Algorithm = "ML-DSA-65"
// Jwt:IssuerKeys:MlDsaKeys:pq-1:PrivateSeedBase64 = "<32 字节 seed 的标准 base64>"
```

`IJwtIssuerKeyRing` 暴露 `ActiveKey`（签发用，`JwtSigning.CreateAccessToken(ring.ActiveKey, ...)`）与 `PublishedKeys`（全部在环密钥，供 `JwtSigning.ExportJwks` 与多密钥验证）。注册即 fail-closed：空环、active key id 未按序数语义精确匹配唯一密钥、PEM/seed 无法解析、RSA 低于 2048 位、ML-DSA 参数集不受支持、RSA 与 ML-DSA 项 key id 冲突或平台不支持 ML-DSA 都会抛错。所有在环密钥都会发布——退役密钥保留到其签发的 token 过期后再移除。ring 不做定时轮换；生成与滚动 PEM 是宿主运维职责。

## 验证与 Claims

适配器要求带过期时间的签名 token，验证精确 issuer、audience、有效期与签名密钥。默认接受 ≥2048 位 RSA 密钥与 RS256 token。ML-DSA-44/65/87 AKP 密钥仅在宿主显式允许精确算法时启用；验证按 `kid` 与算法精确选择一把密钥，拒绝 JWK 私钥/对称密钥材料与未定义扩展成员，不回退到其他密钥或算法族。静态 JWKS 上限 256 KiB、1–64 把唯一公钥。ML-DSA 要求 .NET 10 且平台具备 OpenSSL 3.5+（或等价 OS crypto provider）；平台不支持时创建密钥 fail-closed。

入站 claim 映射已禁用。默认 name claim 为 `sub`、role claim 为 `role`；宿主可设 `NameClaimType`/`RoleClaimType` 匹配其签发方——只影响 claim 在 principal 上的呈现。适配器不创建授权策略、不解释租户 claim、不授权租户切换；授权与可信租户选择在宿主单独配置。

默认时钟偏移 5 秒，可配 0–5 分钟。远程 metadata backchannel 超时默认 15 秒、上限 2 分钟。静态 JWKS 在认证配置时解析；公钥更新经宿主配置滚动下发。远程 OIDC 模式遇未知 kid 由框架 configuration manager 刷新 metadata。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `JwksClientAssertionKeyServiceCollectionExtensions` `JwtIssuerKeyRingServiceCollectionExtensions`
- `PubSoft.Authentication.Jwt`: `ClientAssertion` `ClientAssertionPublicKey` `ConfigJwtIssuerKeyRing` `IClientAssertionKeyProvider` `IClientSigningKeyProvider` `IJwtIssuerKeyRing` `IJwtPublicSigningKeyMaterial` `IJwtSigningKeyMaterial` `JwksClientAssertionKeyOptions` `JwksClientAssertionKeyProvider` `JwtIssuerKeyRingOptions` `JwtIssuerMlDsaKeyOptions` `JwtJwksDocument` `JwtJwksKey` `JwtSigning` `MlDsaSigningKeyMaterial` `RefreshTokenGenerator` `RsaSigningKeyMaterial` `SymmetricSigningKeyMaterial`
## 验证

```bash
dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release --filter FullyQualifiedName~Jwt
bash scripts/verify-package-consumer.sh
```
