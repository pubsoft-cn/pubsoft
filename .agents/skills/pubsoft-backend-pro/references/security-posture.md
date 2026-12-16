# JWT 生产姿态

> 认证是少数"配置错了一切照常直到事故"的部件。启动诊断已覆盖大部分姿态缺口——**启动日志里的 warning 必须清零或显式豁免**。

## 密钥形态决策（三选一互斥，多选少选启动即抛）

| 形态 | 适用 | 姿态要求 |
|---|---|---|
| `SymmetricKey` | 单服务/内部系统 | 务必 `SymmetricKeyId` 钉扎——kid 精确匹配为轮换留路，半配置中间态是静默 401 温床（启动诊断会警告） |
| `JwksJson` / `MetadataAddress` | 多服务/外部 IdP | RS256 只认 JWKS 来源的密钥；禁用 JWKS 不得影响 HS256——无降级路径 |

对称密钥 ≥32 字节真随机，`GenerateSecretKey()` 级高熵材料。口令/短句喂 SHA-256 **不是** KDF——离线暴破面。

## JWKS 拉取韧性（内置事实）

单飞+负缓存+退避——IdP 抖动不会放大成全站 401 风暴。但**上游 JWKS 端点的可用性是你的系统瓶颈**：
监控它，并在 IdP 长时间故障时有明确的降级预案（通常 = 拒绝服务显形，不是 fail-open）。

## kid 轮换节奏

1. 新 kid 加入验证侧密钥集（先验后签）
2. 签发侧切到新 kid
3. 旧 kid 在最长的令牌存活期 + ClockSkew 后撤出验证集

令牌在轮换窗口内必须用对应 kid 精确匹配——这是钉扎语义存在的全部理由。
`TryAllIssuerSigningKeys` 类全开选项 = 放弃钉扎，只在明确无多密钥场景使用。

**能力边界（alpha.30 实证）**：上述重叠窗口只对 JWKS/非对称路径成立。
对称路径只有一个 `SymmetricKey`/`SymmetricKeyId`——**没有验证侧多 key 重叠能力**。
HS256 轮换的现实选项：短令牌寿命 + 硬切换并接受旧令牌即时失效；
或需要零停机轮换就改走 JWKS/非对称。规划密钥形态时先定这条，事后改道成本高。

## denylist 接线

`CheckDenylist=true` 必须先注册 `ITokenDenylist`（`AddPubSoftMemoryTokenDenylist` 单实例 /
`RedisTokenDenylist` 多实例）否则启动即抛。denylist 容量语义见 distributed-state.md——响亮失败禁吞。

## 时钟

宿主 DI 注册单例 `TimeProvider` 时，Edge 会话过期校验与限流器共享此时钟。
测试用 `TestTimeProvider` 驱动时间断言——不要用系统时钟做时序测试（抖动即 flaky）。
