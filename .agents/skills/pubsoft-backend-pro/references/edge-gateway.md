# Edge 网关接线 — 宿主契约

> 核对基准：main——基准版本号单一来源见 `scripts/preflight.py` `SKILL_BASELINE`。
> Edge 是预认证入口——所有防线在认证前，资源边界即安全边界。

## 宿主必须实现的私域

`IEdgeSignKeyProvider` 是**宿主实现**——密钥注册表、轮换、下发是你的私域，框架不接管。
单实例开发用内存密钥池；生产密钥材料的存储/轮换节奏由宿主密钥管理纪律约束。

`IEdgeSignKeyPoolStatus` 的 `Degraded` 状态**必须接入 readiness 探针**——
密钥池降级但健康检查全绿 = 客户端大规模失败时你以为系统健康。

## 远端密钥拉取（RemoteEdgeSignKeyProvider）

- `RefreshOnMissTimeout` 真实约束单次 fetch 上限——不要当它是建议值
- 初始失败状态显形：密钥池空且拉不到 = Degraded，不是"等下次就好"
- JWKS 类端点有单飞+负缓存防惊群，但**你的上游密钥服务 SLA 是系统瓶颈**——监控它

## 会话与状态

| 件 | 单实例 | 多实例 |
|---|---|---|
| Edge 会话 | 内存默认可以 | **必须** `IEdgeSessionStore` 分布式实现 |
| nonce 重放防护 | `MemoryNonceStore` | **必须** `AddPubSoftRedisNonceStore`（或等价） |

跨副本不变量测试（上线门禁）：同一 `(nonce, timestamp, signature)` 对第二实例重放必须拒绝。

## SubCode 机器词表（客户端错误分支唯一合法方式）

顶层 error code 是粗类（跨版本稳定）；分支逻辑**只准**用 `EdgeRpcException.SubCode`：

```
edge.session-invalid      → 触发重登录流程后可重试
edge.nonce-reused         → 安全告警信号, 客户端/中间层有重放或时钟错乱
edge.rate-limited         → 退避重试, 读取 Retry-After
edge.envelope-too-large   → 客户端 bug 或攻击载荷, 不可自动重试
edge.signature-invalid    → 密钥/时钟/实现错误, 检查签发侧 kid 对齐
```

**禁止解析 message 文本做分支**——文案是给人读的，跨版本不保证稳定。

## 预认证资源边界（alpha.29 起的行为变化，升级必看）

- **Envelope 上限**：默认 1 MiB——超限拒绝。大载荷业务显式调 `EdgeGatewayOptions` 上限，不要无意识放宽
- **限流反分区**：per-IP 桶存在聚合语义——共享出口/NAT 后的多个合法客户端共享配额。
  你的客户端若集中在一批出口 IP 后（企业网络/运营商 NAT），按聚合流量校准 `PerIpPermitLimit`，
  否则合法用户互相挤兑
- **clientId 基数约束**：伪造 clientId 无法无限稀释限流（有容量上限+聚合）——这是设计，不是故障

## 签名验证顺序事实

nonce 存在性检查在签名验证**之前**（结构性校验）——重放探测不会消耗签名验证资源，
也不会把重放误报成 invalid-signature。排障时按此顺序读日志。
