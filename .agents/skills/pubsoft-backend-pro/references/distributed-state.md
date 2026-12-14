# 分布式状态 — 多实例生存手册

> 内存实现是单实例开发便利。副本数 >1 时每一处共享状态必须显式分布式化——漏一处就是一个静默事故类。

## 状态件决策表

| 状态件 | 内存实现（单实例限定） | 分布式实现（多实例必须） | 失败形态（用错时） |
|---|---|---|---|
| nonce 重放防护 | `MemoryNonceStore` | `AddPubSoftRedisNonceStore` | 重放跨副本穿透——签名 freshness 检查形同虚设 |
| token denylist | `MemoryTokenDenylist` | `RedisTokenDenylist`（或 EF 实现） | 撤销的令牌在别的副本上继续有效——登出/封禁失效 |
| refresh 族 | `MemoryRefreshTokenFamilyStore` | `RedisRefreshTokenFamilyStore` / EF | 刷新令牌跨副本分裂——用户随机掉线 |
| Edge 会话 | 内存默认 | `IEdgeSessionStore` 分布式实现 | 会话随机失效——客户端无规律 401 |

## 部署不变量（入 CI，不是建议）

1. **跨副本重放**：同一 (nonce, timestamp, signature) 打到第二实例 → 必须拒绝
2. **workerId 唯一性**：`AddPubSoftIdGenerator(workerId)` 每副本唯一（0-31），走配置
   `PubSoft:IdGenerator:WorkerId`——两副本同 id 在负载下静默撞号（Snowflake 冲突且不自检）
3. **撤销一致性**：令牌在副本 A 撤销后立即在副本 B 验证 → 必须拒绝

## 容量语义——响亮失败是特性

denylist/refresh 存储**占满时响亮抛异常**（请求 500 显形），**不是**静默丢弃撤销状态。
这是故意的：静默丢撤销 = 安全控制失效且不报警。

纪律：
- **禁止 catch 吞掉**容量异常——它是扩容信号
- 监控此类异常率 + 存储水位，扩容/清扫在触顶前完成
- TTL 按业务会话上限校准——denylist 条目只需要活到原令牌自然过期

## Redis 使用注意

- nonce 用原子 `SET NX EX` 语义——检查-再-写入的两步操作在分布式下是 race 漏窗
- 大 key 清理走游标式遍历，不用 KEYS 全量扫（生产 Redis 阻塞事故的经典来源）
