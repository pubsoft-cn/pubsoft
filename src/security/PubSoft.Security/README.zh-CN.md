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

`ITokenDenylist` 是吊销真相源：`DenyAsync` 记录 token id（`TokenDenyIds.ForToken`=原始 token 的 SHA-256，或 jti 等稳定 id）直至该 token 自身过期；`IsDeniedAsync` 响应每次请求的吊销检查。条目随 token 过期自清——名单不会比被吊销的 token 活得更久。过期残留由写入 cadence 清扫回收（每五分钟至多一次全量扫描、摊销在写入路径上，无后台线程），叠加容量触发清扫——空闲压力不再等到硬上限。`AddPubSoftMemoryTokenDenylist` 注册有界进程内实现——仅单实例；多实例部署须注册共享实现（如 `PubSoft.Security.Redis`）。键命名空间是调用方自选约定，各自表达不同吊销语义：token 哈希拒绝精确单张 token；原始 `jti` 值拒绝单次签发；`sub:42` 类带前缀主体键拒绝呈现该主体的一切 token——包括条目写入后才签发的 token，这是哈希形态永不能覆盖的语义。ASP.NET bearer 适配器（`PubSoft.Authentication.Jwt.AspNetCore`）恒检查哈希，claim 派生键族须显式启用；每个部署选定一套前缀方案并在写入侧与检查侧保持一致。**主体键是永久禁令语义**：被拒的 `sub:42` 连条目写入后新签发的 token 一并杀死——主体在条目过期前永远无法再认证。这是账号删除的正确形态，却是改密、账号禁用、全端登出的错误形态——那些场景里吊销后新登录的会话必须存活，它们属于吊销纪元（见下），绝不属于主体 deny 条目。注意：进程内吊销状态不跨重启——重启后已吊销的 access token 在剩余 TTL 内会复活，除非使用共享/持久化 store。

## 主体吊销纪元

`ISubjectRevocationEpochStore` 是吊销名单的会话吊销对应物：`SetEpochAsync` 为派生主体键（与主体 deny 条目同一 `前缀 + 精确 claim 值` 键族，如 `sub:42`）记录一个吊销时刻，bearer 适配器拒绝一切 `iat` 不晚于该纪元的 token。纪元**之后**签发的 token——重新登录——存活。这就是改密、账号禁用、全端登出背后的 security-stamp 语义：吊销是时间戳比较，不是永久禁令。纪元写入单调——回退写入是 no-op，因为纪元后退会让已被杀死 token 复活。标记会过期：`expiresAt` 必须不短于该主体最长的 refresh 族寿命，否则纪元可能在前纪元 refresh 链仍在流转时提前失效。不带可解析 `iat` 的 token 无法证明自己在纪元之后，凡其主体存在纪元即被拒——纪元检查永不 fail-open。`AddPubSoftMemorySubjectRevocationEpochStore` 注册进程内实现——仅单实例且纪元不跨重启；生产注册共享/持久化实现（`PubSoft.Security.Redis`、`PubSoft.Security.EntityFrameworkCore`）。

吊销 access token 只是会话吊销的一半：前纪元 refresh 族会持续铸出纪元后的 access token 从而击穿纪元。宿主的吊销流程（改密、禁用、强制登出）里每次写纪元必须配对同主体的 `RefreshTokenFamilyService.RevokeSubjectAsync`，让长寿命 refresh 链与 access token 同死。铸造侧开箱自洽：`JwtSigning.CreateAccessToken` 拥有并恒签发 RFC 7519 NumericDate 形状的 `iat`——调用方无法自行注入。

## 边界

无效输入、容量耗尽、存储不可用一律 fail closed。密钥与凭据不进日志和异常。ASP.NET Core 中间件面（HMAC 中间件、IP 限流、安全头）在 `PubSoft.AspNetCore`。安全模型细节见[安全与密码学](../../../docs/security-cryptography.zh-CN.md)。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.Extensions.DependencyInjection`: `RefreshTokenFamilyServiceCollectionExtensions` `TokenDenylistServiceCollectionExtensions`
- `PubSoft.Security`: `ISubjectRevocationEpochStore` `MemorySubjectRevocationEpochStore` `DataMaskingOptions` `DataMaskingService` `HmacSignatureEncoding` `HmacSignatureHeaders` `HmacSignatureOptions` `HmacSignatureResult` `HmacSignatureValidator` `HmacTimestampUnit` `INonceStore` `IRefreshTokenFamilyStore` `ITokenDenylist` `MemoryNonceStore` `MemoryRefreshTokenFamilyStore` `MemoryTokenDenylist` `PasswordHasher` `PasswordVerificationResult` `RateLimitResult` `RateLimiter` `RateLimiterOptions` `RefreshConsumeResult` `RefreshRotationResult` `RefreshRotationVerdict` `RefreshTokenFamilyOptions` `RefreshTokenFamilyRecord` `RefreshTokenFamilyService` `RefreshTokenIssue` `TokenDenyEntry` `TokenDenyIds`
- `PubSoft.Security.RateLimiter`: `RateLimitStats`
