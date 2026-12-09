---
purpose: JWT 签名从 RSA-only 向显式 ML-DSA 迁移的运维指南。
audience: 规划 JWT 抗量子迁移的 PubSoft 宿主运维与集成开发者。
owner: PubSoft 维护组
last-reviewed: 2026-12-09
---

# JWT 抗量子迁移指南

[English](jwt-pqc-migration.md) | **简体中文**

本指南说明 PubSoft 签发与验证的 JWT 如何从 RSA-only 迁移到显式受控的 RS256/ML-DSA 迁移姿态。它**不**表示传输层、外部 OAuth provider 或中国商密合规已经由本次库改动自动解决。

## 范围与非目标

范围内：

- 签发侧 RSA/ML-DSA key ring；
- AKP public JWKS 发布与消费；
- `private_key_jwt` client assertion；
- 静态 JWKS、远程 OIDC metadata、Dual JWT 验证；
- 迁移期显式算法白名单。

范围外或宿主/平台职责：

- HTTPS/MQTTS/AMQPS 的 TLS hybrid key exchange（如 `X25519MLKEM768`）；
- 支付宝或第三方 OAuth provider 的签名算法迁移；
- KMS/HSM 私钥托管；
- SLH-DSA 与 composite 签名（目前不是稳定的默认 JOSE/.NET 承诺）；
- 中国 NGCC/商密合规——需要未来独立算法路线。

HS256 不是公钥签名的抗量子替代方案；只有宿主明确选择共享密钥信任模型时才应使用。

## 平台能力底线

ML-DSA 是运行时/平台能力，不只是 .NET target framework 能力。

- 使用 .NET 10 或更高版本。
- Linux 上使用带 OpenSSL 3.5+ 的运行环境；OpenSSL 3.0.x 不足支撑 .NET 的 ML-DSA 路径。
- 不要根据 OS 名称或 TFM 推断支持与否，必须运行时探测：

```csharp
if (!System.Security.Cryptography.MLDsa.IsSupported)
    throw new PlatformNotSupportedException("ML-DSA is unavailable on this host.");
```

当平台不支持 ML-DSA 却创建 ML-DSA key 或显式允许 ML-DSA 验签算法时，PubSoft 会 fail-closed；不会静默降级到 RSA 或 HS256。bearer 注册会暴露 `jwt-asymmetric-algorithms` 与 `jwt-mldsa-platform` startup diagnostics 条目；Dual JWT AuthServer 注册会暴露对应的 `jwt-authserver-algorithms` 与 `jwt-authserver-mldsa-platform` 条目，并在宿主显式关闭 `aud` 校验时给出 `jwt-authserver-audience` 警告。托管 `MapPubSoftJwks()` 也会在映射时输出启动日志，列出公钥数量与已发布算法，便于运维在 rollout 中确认 AKP key 是否真正暴露。

## Token 与 JWKS 尺寸规划

ML-DSA 签名明显大于 RSA-2048 签名。上线前必须验证代理、ingress、WAF 与弱网络路径。

| JOSE 算法 | 公钥 | 签名 | JWT 中签名 base64url 约值 |
|---|---:|---:|---:|
| RSA-2048/RS256 | modulus 组件 256 字节 | 256 字节 | ~343 |
| ML-DSA-44 | 1,312 字节 | 2,420 字节 | ~3,227 |
| ML-DSA-65 | 1,952 字节 | 3,309 字节 | ~4,412 |
| ML-DSA-87 | 2,592 字节 | 4,627 字节 | ~6,170 |

签名只是 compact JWT 的一段；header/payload 还会增加长度。按宿主真实 claims 测量 token，并测试实际 reverse proxy/header 限制（常见 8 KiB/16 KiB）。多 key 轮换也会增加 JWKS 文档大小与缓存占用。仓库 ML-DSA 测试固定三种参数集的编码签名尺寸、断言最小 claims token 低于 8 KiB，并把本地 sign/verify 吞吐事实记录到 `internal/repro/jwt-mldsa-measurements.md`；这些测量用于容量规划，不是跨硬件 SLO。

## 迁移状态

必须使用显式状态，不得依赖隐式算法回退。

1. **RS256-only（默认兼容态）**——当前默认，不接受 ML-DSA。
2. **RS256 + ML-DSA-65（迁移态）**——两种算法显式允许；issuer 启用 ML-DSA 前必须先升级 consumer。
3. **ML-DSA-65-only（目标态）**——所有 RS256 token/assertion 过期后移除 RSA 验证。

除非尺寸或保障级别有明确理由，优先选择 ML-DSA-65。不要把 HS256 混入非对称算法白名单。

## 推荐 rollout

### 阶段 0 — 资产盘点与环境门禁

- 盘点 issuer、consumer、client-assertion verifier、密钥来源、token 寿命与 JWKS 缓存 TTL。
- 部署能通过平台能力探测的运行时。
- 经真实代理路径测量现有 header/token 尺寸。
- 发布新密钥前建立可回滚的密钥管理流程。

### 阶段 1 — 先升级 consumer，保持 RS256-only

先升级消费方。默认仍是 RS256-only，因此本阶段不应改变线上 wire 行为；但它让 consumer 具备 AKP key 形状与显式算法策略能力。

### 阶段 2 — 发布尚未激活的 ML-DSA 公钥

issuer key ring 同时配置现有 RSA active key 与新的 ML-DSA key。所有在环 key 都发布进 JWKS；只有 `ActiveKeyId` 用于签发新 token。`ActiveKeyId` 必须按序数语义精确匹配唯一已配置 key。

```json
{
  "Jwt": {
    "IssuerKeys": {
      "ActiveKeyId": "rsa-current",
      "Keys": {
        "rsa-current": "<来自宿主 secret store 的 RSA 私钥 PEM>"
      },
      "MlDsaKeys": {
        "pq-next": {
          "Algorithm": "ML-DSA-65",
          "PrivateSeedBase64": "<32 字节 seed 的标准 base64>"
        }
      }
    }
  }
}
```

重新部署 issuer，确认 `/.well-known/jwks.json` 同时包含 RSA key 与 AKP key。AKP key 只能包含 `kty`、`kid`、`alg` 与公钥 `pub`，绝不能包含私钥 `priv`。PubSoft 发布端始终输出 `alg`；消费端也兼容缺少可选 `alg` 的旧式远程 JWKS metadata——根据 RSA `kty` 或 AKP 公钥精确长度推导唯一安全算法。静态 JWKS 配置保持更严格，仍要求显式 `alg`。

### 阶段 3 — consumer 显式允许两种算法

静态/远程 bearer 验证：

```csharp
options.AllowedAsymmetricAlgorithms =
[
    SecurityAlgorithms.RsaSha256,
    SecurityAlgorithms.MlDsa65
];
```

Dual JWT AuthServer 配置：

```json
{
  "AuthServer": {
    "Issuer": "https://identity.example",
    "JwksUri": "https://identity.example/.well-known/jwks.json",
    "Audience": "api",
    "AllowedAlgorithms": [ "RS256", "ML-DSA-65" ]
  }
}
```

`AuthServer:Audience` 默认必填。此前遗漏该值的 Dual JWT 宿主升级后会在注册期失败，而不是继续静默接受 issuer 为其他 API 签发的 token；唯一的兼容逃生门是显式且危险的 `AuthServer:AllowUnvalidatedAudience = true`。远端 AuthServer JWKS 消费上限为 256 KiB 与 64 把唯一 key，且 key id 不得重复。

等待配置 rollout 与远端 JWKS 缓存过期后再进入下一步。token 按精确 `kid` 与精确 `alg` 路由、解析与验证；未知 key、JWK 私钥/对称密钥材料、未定义 JWK 扩展成员、跨算法误用与隐式 fallback 继续被拒绝。

### 阶段 4 — 切换 issuer active key

所有目标 consumer 都接受 ML-DSA-65 后，把 `ActiveKeyId` 改为 ML-DSA key 并重新部署 issuer。RSA key 继续留在 ring 中作 verify-only，直到其签发的全部 RS256 token 过期，并额外覆盖时钟偏移与 consumer 缓存传播时间。

### 阶段 5 — 退役 RSA

先从 issuer ring 移除 RSA key，观察认证失败与 JWKS consumer 行为。退役窗口结束后，再从 consumer 白名单移除 RS256，进入 ML-DSA-only 目标态。

回滚也必须显式执行：恢复 RSA active key，或重新把 RS256 加入 consumer 白名单。不得通过放宽验证或在非对称端点启用 HS256 来回滚。

## Client assertion 迁移

`private_key_jwt` 迁移顺序相同：

1. 先升级 verifier 宿主，使 client-key registry/provider 能消费 RSA 与 AKP public JWK。
2. 发布或注册客户端 AKP 公钥；注册表必须保持只存公钥。
3. 确认精确 `kid` 与 `alg` 只解析到一把公钥。
4. 切换 client signer 到 ML-DSA key material。
5. 在 assertion 最大寿命、缓存与负缓存窗口全部过后移除旧 RSA 公钥。

`ClientAssertionPublicKey` 只快照公钥 JWK 材料。RSA `d/p/q/dp/dq/qi/oth`、AKP `priv` 或对称 `k` 等私钥/秘密字段一律拒绝；否则可能被静默忽略的未定义扩展成员也一律拒绝。

## 消费方 Public API 迁移说明

alpha API 已从 RSA 形状改为 crypto-agile：

- issuer ring 项类型从 `RsaSigningKeyMaterial` 改为 `IJwtPublicSigningKeyMaterial`；
- `JwtSigning.CreateAccessToken`、`ValidateAccessToken`、`ExportJwks` 改用算法中立 key-material 接口；
- `ClientAssertion.Sign` 接受 `IJwtPublicSigningKeyMaterial`；
- `ClientAssertionPublicKey` 从 `RSAParameters` record 改为不可变 public-JWK 快照；
- `JwtJwksKey` 可表达 RSA（`n/e`）或 AKP（`pub`）公钥；
- bearer/Dual 默认仍为 RS256-only，ML-DSA 只能经显式白名单启用。

这些是已写入 package compatibility suppressions 的 alpha 期有意 breaking changes。只使用文档化 DI 与高层 `JwtSigning` 流程的消费方通常重新编译即可；直接构造 RSA record 或依赖 RSA 专属签名的消费方须迁移到上述接口。

## 上线验收清单

生产 rollout 前至少验证：

- 所有必须处理 ML-DSA 的 issuer/verifier 运行时 `MLDsa.IsSupported` 为 true；
- 静态与远端 JWKS consumer 均按 `kid` 与 `alg` 精确解析唯一 key；
- 未知 `kid`、错误算法族、错误 AKP 长度、JWK 私钥/对称密钥字段、未定义 JWK 扩展成员全部 fail-closed；
- hosted JWKS 只发布公钥参数；
- 真实 ML-DSA-65 token 能通过实际 proxy/WAF/header 路径；
- key rollover 在旧 token 全部过期后才移除旧 key；
- 发布流水线中的 Native AOT 与 package-consumer smoke 全部通过；
- 对存在 harvest-now-decrypt-later 风险的链路，TLS hybrid key exchange 作为独立部署迁移继续推进。
