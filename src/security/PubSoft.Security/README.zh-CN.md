---
purpose: PubSoft.Security 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-11
---

# PubSoft.Security

[English](README.md) | **简体中文**

通用安全原语，零包依赖——密码哈希、PII 脱敏、HMAC 防重放、有界进程内限流器。

## 密码哈希

```csharp
var hash = PasswordHasher.Hash(password);                 // PBKDF2-HMAC-SHA256，随机盐
var result = PasswordHasher.VerifyAndRehash(password, storedHash);
if (result.Succeeded && result.ReplacementHash is { } next)
    SaveUpgradedHash(next);                               // 宿主在自己事务中持久化
```

PBKDF2-HMAC-SHA256，随机 16 字节盐、默认 600,000 迭代。`VerifyAndRehash` 同时验证受支持的旧格式（无盐 SHA-256、低工作因子哈希）并返回 `ReplacementHash`——让调用方透明升级存量哈希，与登录状态更新在同一事务持久化。助手不加载用户、不更新 security stamp、不计失败次数。

## PII 脱敏

`DataMaskingService` 为日志/诊断脱敏，可见长度选项经验证。非匿名化，不替代访问控制；配置的可见区间会暴露整个短输入时整体脱敏。

## HMAC 防重放

`HmacSignatureValidator` 验证 `method`/`path+rawQuery`/`timestamp`/`nonce`/`bodyHash` 签名，定时常量比较。nonce 经 `INonceStore` **仅在签名验证通过后**占用；`MemoryNonceStore` 有界且进程内——多实例部署须注册分布式实现（`PubSoft.Security.Redis`）。过期 nonce 除容量触发外还按五分钟 cadence 在写入路径清扫，短寿命条目突发不会一直滞留到硬上限。

## 限流

`RateLimiter` 是有界单进程滑动窗口限流器，按标识符原子记账。它在按标识符定相的帧上使用标准加权近似 `previous_window * (1 - elapsed/window) + current_window`，且只有当前请求仍放得下加权配额才放行——无需保存逐请求时间戳即可拒绝固定窗口边界的双倍突发。拒绝响应的 `ResetTime` 是按衰减精确解算的最早可准入时刻（帧内计数单独撑爆配额时跨 rollover 求解），`Retry-After` 因此精确而非保守的帧边界。非集群级——共享配额用网关或经评审的分布式实现。无效标识符与容量耗尽 fail closed。

## Refresh Token 族轮换

`RefreshTokenFamilyService` 在族内轮换不透明 refresh token：每次出示的 token 被原子消费并签发后继，按 SHA-256 哈希键控——原始 token 不落库。服务先持久化仅存哈希的后继记录，再原子消费出示的 token；后继保存失败时原 token 仍可重试，而不会把这次重试误判成重用。出示已消费的 token 视为泄露信号，吊销**整个族**（`RefreshRotationVerdict.ReuseDetected`）；已吊销的族对后续任何轮换 fail-closed。如果 consume 随后报告重用/吊销，或进程在两次存储操作之间崩溃，可能留下未返回的后继记录直至过期；其原始 token 不可知，重用吊销仍会阻止它被使用，残留由 token TTL 约束。成功 consume 后的崩溃仍是分布式 exactly-once 边界——轮换按设计不可重放，因为原始后继 token 永不落库。族有独立于单 token `TokenLifetime` 的绝对期限 `FamilyMaxLifetime`；`RevokeSubjectAsync` 吊销某 subject 全部已知族（全端登出）。吊销标记自身也有边界：自定义 store 调用方必须让 `until` 截止时间不早于任何存活 token 的族过期时间，否则标记先过期后，被吊销族可能重新可用。`AddPubSoftMemoryRefreshTokenFamily` 注册有界进程内 store——仅单实例；多实例部署须注册共享 `IRefreshTokenFamilyStore`（如 `PubSoft.Security.Redis`），且进程内状态不跨重启保留。

## Token 吊销名单

`ITokenDenylist` 是吊销真相源：`DenyAsync` 记录 token id（`TokenDenyIds.ForToken`=原始 token 的 SHA-256，或 jti 等稳定 id）直至该 token 自身过期；`IsDeniedAsync` 响应每次请求的吊销检查。条目随 token 过期自清——名单不会比被吊销的 token 活得更久。过期残留由写入 cadence 清扫回收（每五分钟至多一次全量扫描、摊销在写入路径上，无后台线程），叠加容量触发清扫——空闲压力不再等到硬上限。`AddPubSoftMemoryTokenDenylist` 注册有界进程内实现——仅单实例；多实例部署须注册共享实现（如 `PubSoft.Security.Redis`）。注意：进程内吊销状态不跨重启——重启后已吊销的 access token 在剩余 TTL 内会复活，除非使用共享/持久化 store。

## 边界

无效输入、容量耗尽、存储不可用一律 fail closed。密钥与凭据不进日志和异常。ASP.NET Core 中间件面（HMAC 中间件、IP 限流、安全头）在 `PubSoft.AspNetCore`。安全模型细节见[安全与密码学](../../../docs/security-cryptography.zh-CN.md)。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `RefreshTokenFamilyServiceCollectionExtensions` `TokenDenylistServiceCollectionExtensions`
- `PubSoft.Security`: `DataMaskingOptions` `DataMaskingService` `HmacSignatureEncoding` `HmacSignatureHeaders` `HmacSignatureOptions` `HmacSignatureResult` `HmacSignatureValidator` `HmacTimestampUnit` `INonceStore` `IRefreshTokenFamilyStore` `ITokenDenylist` `MemoryNonceStore` `MemoryRefreshTokenFamilyStore` `MemoryTokenDenylist` `PasswordHasher` `PasswordVerificationResult` `RateLimitResult` `RateLimiter` `RateLimiterOptions` `RefreshConsumeResult` `RefreshRotationResult` `RefreshRotationVerdict` `RefreshTokenFamilyOptions` `RefreshTokenFamilyRecord` `RefreshTokenFamilyService` `RefreshTokenIssue` `TokenDenyEntry` `TokenDenyIds`
- `PubSoft.Security.RateLimiter`: `RateLimitStats`
