---
purpose: PubSoft.Identity 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-31
---

# PubSoft.Identity

[English](README.md) | **简体中文**

`PubSoft.Identity` 提供框架无关的用户模型与只读 profile 契约。基础 tenant-aware 用户聚合用 `IdentityUser`；传递不含凭据的 profile 数据用 `IdentityUserSnapshot`。

```csharp
using PubSoft.Identity;

public sealed record UserProfile(
    long Id,
    string UserName,
    string Name,
    string? PhoneNumber) : IIdentityUser;

IIdentityUser profile = new UserProfile(42, "jdoe", "Jane Doe", null);
IdentityUserSnapshot snapshot = IdentityUserSnapshot.FromUser(profile);
```

快照把 `Id`/`UserName`/`Name`/`PhoneNumber` 复制为只读属性；`FromUser` 拒绝 null。契约不定义校验、归一化、唯一性、持久化或生命周期。

## IdentityUser 与持久化

profile 不含凭据——无密码、token、密钥字段；也不确立认证、角色、权限、租户归属或授权策略。这些决策归宿主的身份/授权边界。

`IdentityUser` 继承 `FullAuditedAggregateRoot`：应用分配的正数 ID、可选 `TenantId`、profile 字段、`NormalizedUserName`、可选 `PasswordHash` 与 `SecurityStamp`。用户名经 trim + `ToUpperInvariant` 归一化——提供稳定比较键但不强制唯一性。可选 EF mapping `ConfigurePubSoftIdentityUsers()` 提供 `(TenantId, NormalizedUserName)` 唯一索引并继承 tenant/软删过滤器；非空 TenantId 由索引保证唯一，Host 级（`TenantId=null`）唯一性须按 provider 的 NULL 唯一索引行为显式处理。

`SetPasswordHash` 接受不透明编码哈希而非明文——哈希用 `PubSoft.Security.PasswordHasher` 生成/验证。设置或移除哈希会轮换 `SecurityStamp`；仅为模型更新——宿主须持久化并在 token/session 策略中校验 stamp 才能使既有会话失效。模型提供 `AccessFailedCount`、`LockoutEnd` 以及记录/重置失败和设置锁定的方法，但不选择失败阈值或时长、不在认证时强制执行锁定，也不提供并发安全的失败计数；阈值、时长、认证策略和持久化保障由宿主负责。

`IdentityUserLogin` 表示外部登录绑定。对 app-scoped provider（如开放平台小程序），查找身份是 `(LoginProvider, AppId, ProviderKey)`：`ProviderKey` 是该应用作用域内的 provider 用户标识（通常是 app-scoped openid）；`UnionId` 只是可选的跨应用相关键，绝不能替代 app-scoped provider key。新绑定必须走 `IdentityUserLogin.CreateAppScoped(...)`。旧构造函数保留给应用域未知的迁移行；这类行以空字符串 `AppId` 作为显式 legacy/unknown 哨兵。宿主确认真实作用域后，可用 `CompleteAppScope(appId, unionId)` 对 legacy 行做一次性自愈。`ExtJson` 是不透明 provider 元数据，不是可查询身份键的存储机制。

可选的 `PubSoft.EntityFrameworkCore.ConfigurePubSoftIdentityUserLogins()` mapping 添加 `(TenantId, LoginProvider, AppId, ProviderKey)` 唯一索引、`(TenantId, LoginProvider, UnionId)` union 相关查询索引、`UserId` 查询索引和 provider 扩展用的 `ExtJson` 列。legacy 行使用空字符串哨兵而不是 null，因此未知作用域行在各关系数据库 provider 上仍能保持彼此唯一，宿主可以在迁移窗口内显式分类处理。mapping 不添加外键，也不保证绑定用户与当前行属于同一租户，宿主须在绑定和认证流程中维护该关系。本包不实现 provider 认证、绑定生命周期或 OAuth token 存储。

EF mappings 均为 opt-in，不自行建表/迁移；将相关实体加入宿主 DbContext 并应用对应配置后，由宿主生成 provider 迁移。mapping 保存不透明密码哈希，但不实现密码验证、锁定强制执行、security-stamp token 校验或登录事务。Host 级用户唯一索引行为须由宿主选择并在目标数据库 provider 上测试。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `PubSoft.Identity`: `IIdentityUser` `IdentityUser` `IdentityUserLogin` `IdentityUserSnapshot`

机器维护的完整公开 API 面以 [English README](README.md) 中的生成块为准；本地化页面不复制机器块，避免双语漂移。
