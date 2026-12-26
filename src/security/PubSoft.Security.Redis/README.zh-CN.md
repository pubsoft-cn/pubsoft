---
purpose: PubSoft.Security.Redis 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Security.Redis

[English](README.md) | **简体中文**

`PubSoft.Security.Redis` 实现 `PubSoft.Security.INonceStore` 契约，用于多实例部署的 HMAC 请求验证。nonce 以单条 Redis `SET NX` + TTL 原子占用；Redis Cluster 下各 key 独立路由。同 scope+nonce 的并发占用在 key 存活期内至多成功一次。

适配器在构造 Redis key 前对长度分隔的 scope+nonce 做哈希——原始 app ID/nonce 不进 key 名。配置部署专属的 `KeyPrefix` 与 Redis database；所有需共享重放保护的实例必须指向同一 Redis 部署、同一 database、同一前缀（拓扑形态不限——单点/Sentinel/Cluster 语义等价）。单条 Lua 读取 Redis 服务器时间并仅在绝对接受窗口尚未过期时原子设置剩余 TTL——应用与 Redis 主机的时钟同步仍是运维要求。

## 注册

以宿主管控的共享 multiplexer 注册：

```csharp
services.AddPubSoftRedisNonceStore(connection, options =>
{
    options.KeyPrefix = "production:edge-a:hmac-nonce:";
});
```

## Refresh Token 族轮换

`AddPubSoftRedisRefreshTokenFamilyStore` 注册多实例 refresh-token 轮换的共享 `IRefreshTokenFamilyStore`。token 记录是 `{KeyPrefix}{f:familyId}:tok:{sha256}` 下的 hash；族吊销标记与其 token 共享 `{f:familyId}` hash tag，consume 脚本在同槽单步内完成"查吊销标记 + 置 used"——Redis Cluster 下安全。`tokptr:` 指针 key 解析 hash → familyId，`sub:` set 索引 subject → familyIds。

一次保存横跨 cluster slot（token 记录、`tokptr`、`sub:`），不可能是单条 Redis Cluster 事务。每一步都幂等；连接/超时类瞬时故障会有界重试整次保存（`SaveMaxAttempts`，指数退避上限 `SaveRetryMaxDelay`），而不是猜测哪一步已落盘。已过期记录在任何写入前拒绝。重试耗尽后保留原始异常，并增加 `pubsoft.security.redis.refresh_token.save_retry_exhausted` 指标。

`sub:` set 是加速索引，不是吊销真相源。`RevokeSubjectAsync` 读取索引后，还会在配置前缀下按有界 `SCAN` 对 token 记录做对账，吊销两个视图的并集；仅靠扫描找回的族会增加 `pubsoft.security.redis.refresh_token.subject_index_recovered_families` 指标。扫描分页与并发由 `RevocationScanPageSize`/`MaxRevocationScanKeys` 约束；超出预算、任一非副本扫描端点断开、或 cluster 拓扑未覆盖全部 slot，都会响亮失败，而不是基于不完整 key 视图静默吊销。Redis `SCAN` 仍会在内部遍历整个逻辑库，因此该预算约束的是命中的 token 记录处理量而非全 keyspace 扫描成本；在意该运维成本时应把 store 放在独立 database/prefix。Cluster 扫描在 StackExchange.Redis 能区分拓扑时优先使用发现的拓扑，避免配置 DNS 端点与节点宣告地址重复导致同一 primary 被重复扫描；扫描开始前拓扑必须覆盖完整 cluster slot 空间。`RevocationScanFallbackEnabled=false` 会退回仅索引吊销——这是显式的性能/安全权衡，不是推荐默认值。Redis 单 key 原子性之外仍有一个残余竞态：同一 subject 的全新签发如果在扫描/吊销标记写入之后才完成，可能错过本轮吊销。要闭合该硬保证，需要 subject revocation epoch / 版本化 token 校验契约；要求严格"先登出、后新登录"语义的部署必须在宿主侧编排该顺序。

与 nonce 相同的持久化边界：Redis 故障切换丢失已确认写，可能复活已消费 token 或丢失吊销标记——按威胁模型调持久化/复制配置。配合 `PubSoft.Security` 的 `AddPubSoftRefreshTokenFamilyService` 使用。

## Token 吊销名单

`AddPubSoftRedisTokenDenylist` 注册共享 `ITokenDenylist`——多实例校验方的吊销真相源。每条 deny 条目是 `{KeyPrefix}{tokenId}` 下的 hash key，随被吊销 token 自身过期自动清除。持久化边界同样适用：Redis 故障切换丢失已确认写，已吊销 token 在剩余 TTL 内可能复活。配合 `PubSoft.Authentication.Jwt.AspNetCore` 的 `PubSoftJwtBearerOptions.CheckDenylist` 做逐请求检查。

## 主体吊销纪元

`AddPubSoftRedisSubjectRevocationEpochStore` 注册共享 `ISubjectRevocationEpochStore`——多实例验证侧的会话吊销（改密、账号禁用、全端登出）。每个标记存于 `{KeyPrefix}{subjectKey}`，值为纪元时间戳，按配置期限过期；写入是 Lua 脚本内的单调比较交换，并发吊销恒收敛到更晚的纪元。键空间与 token 吊销名单不相交——两种吊销语义即使同前缀也永不碰撞。配合 `PubSoft.Authentication.Jwt.AspNetCore` 的 `CheckRevocationEpoch` 使用，写入侧须配对 refresh 族吊销。

## 运维边界

Redis 位于请求授权路径上——连接错误直接传播，不回退 `MemoryNonceStore`。按部署配置 multiplexer 的认证、TLS、超时与网络策略。取消只停止等待 Redis 操作，无法回滚已发出的命令——被取消的占用可能仍消耗该 nonce 直至过期，对防重放而言这是 fail-closed。

Redis 提供的是单 nonce key 的原子性，不是跨 Redis 数据丢失或可能丢失已确认写入的 failover 配置的持久保证。按威胁模型选择持久化/复制设置并在运维中验证 failover 行为。内存 store 只适用于单进程或测试。

集成测试用两个独立客户端对三主 Redis Cluster 验证并发占用唯一胜者、scope 隔离与过期/复用——不替代部署专属的故障转移验证。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `RedisNonceStoreServiceCollectionExtensions` `RedisRefreshTokenFamilyStoreServiceCollectionExtensions` `RedisSubjectRevocationEpochStoreServiceCollectionExtensions` `RedisTokenDenylistServiceCollectionExtensions`
- `PubSoft.Security.Redis`: `RedisNonceStore` `RedisNonceStoreOptions` `RedisRefreshTokenFamilyStore` `RedisRefreshTokenFamilyStoreOptions` `RedisSubjectRevocationEpochStore` `RedisSubjectRevocationEpochStoreOptions` `RedisTokenDenylist` `RedisTokenDenylistOptions`
