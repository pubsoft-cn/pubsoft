---
name: pubsoft-backend
description: |
  Build correct multi-tenant business backends on the PubSoft framework (.NET, MIT, fail-closed).
  Use this skill when the user asks to implement CRUD APIs, business backends, admin systems,
  SaaS-style multi-user applications, permission/audit/tenant-scoped services, or when integrating
  any PubSoft.* NuGet package — especially authentication, permission authorization, EF persistence,
  member scoping, soft-delete, and audit trails.

  Trigger scenarios — use when the user mentions any of:
  - PubSoft, pubsoft, 后端框架, backend framework, 业务后端
  - multi-tenant, tenant isolation, 多租户, 租户隔离
  - member scope, per-user data isolation, 用户数据隔离, 行级权限
  - permission, RBAC, bit-permission, 权限, 位权限, 权限位图
  - audit trail, audit log, 审计, 审计日志, 取证
  - soft delete, purge, 软删除, 物理删除
  - CRUD API, admin backend, 后台系统, 管理后台
  - JWT bearer, token authentication, 令牌认证, 登录鉴权
  - Snowflake id, long primary key, 雪花ID, 主键设计
  - minimal API endpoint filter, endpoint authorization
  - fail-closed, 显式组装, anti-magic framework, 反魔法
  - EF Core query filter, global filter, 全局过滤器
description_zh: "PubSoft 后端架构技能：在 PubSoft 框架上正确构建多租户业务后端——认证装配、位权限、member 数据隔离、软删除、审计取证，全部 fail-closed 默认。内含实证陷阱簿，先读避坑。"
description_en: "PubSoft backend architecture skill: build correct multi-tenant business backends on PubSoft — auth assembly, bit-permissions, member-scoped isolation, soft-delete, audit. Includes empirically-derived trap catalog; read before integrating."
version: 0.1.0
homepage: https://github.com/pubsoft-cn/pubsoft
license: MIT
allowed-tools: Read,Write,Bash
---

# PubSoft Backend — 正确装配业务后端

PubSoft 是 fail-closed 的显式组装框架：**能力照单全收（租户/权限/审计/软删），魔法逐条拒绝**。
没有程序集扫描、没有拦截器黑盒、没有 fail-open 便利——作为交换，每个错误都精确报出病灶。

**框架拒绝你时，先怀疑自己。** 这是使用 PubSoft 的第一原则。

## 环境准备（无 .NET SDK 时）

PubSoft 面向 .NET 10。先检测：

```bash
dotnet --list-sdks    # 需要 10.0.x; 缺失则用户级安装 (无需 sudo):
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$PATH"
```

中国大陆网络 restore 慢/超时，用境内镜像（`NuGet.Config` 或 `dotnet nuget add source`）：
`https://nuget.cdn.azure.cn/v3/index.json`（同步 nuget.org，PubSoft 包可解析）。

## ⚠️ 写代码前必读：陷阱簿

`references/traps.md` 是实证摩擦清单，含源码级根因。**三分钟读完，避免数小时调试。**
最贵的三个：

1. **T1 JWT kid 静默 401** — 签名正确但无日志拒绝，半配置中间态
2. **T2 双 accessor 混淆** — `AddCurrentSubjectAccessor` ≠ `AddAuthenticatedSubjectAccessor`
3. **T3 member 不自动赋值** — tenant 自动 member 不，写 null 被守卫拒绝（设计，不是 bug）

## 装配顺序（deviation = 运行时故障）

`templates/Program.cs` 是编译实测的完整骨架，直接复制改造，不要从空文件开始。

```
1. JWT bearer     AddPubSoftJwtBearer(...)            — 对称模式必须做 kid 决策 (T1)
2. 主体解析        AddAuthenticatedSubjectAccessor("sub", issuer)   ← 权限过滤器依赖!
                    (可选) AddCurrentSubjectAccessor(dialect, issuer)  ← 富 claim 才需要
3. 租户上下文      AddPubSoftTenantContext()
4. member 环境    AmbientMemberScopeContext 注册单例 (PubSoft.Domain)
5. 审计           AddPubSoftAudit(o => 捕获标志 opt-in)   ← 不要再调 UsePubSoftAudit() (T9)
                  + AddCurrentSubjectAuditActor()
6. EF 持久化      AddPubSoftEfCoreAuditPersistence<TDbContext>()
                  + AddPubSoftAuditChangeCapture()
                  DbContext 三纪律:
                    OnModelCreating 调 ConfigurePubSoftAuditPersistence() (T8)
                    ctor 透传 ISaveChangesHook (T11)
                    base.OnModelCreating 必须先调
7. 权限授予        注册 IPermissionGrantProvider 实现
8. 端点           group.AddPubSoftPermissionAuthorization()
                  .WithMetadata(new RequirePermissionAttribute(module, flags))
```

## 包选择决策树

```
需要…                          装这个包
─────────────────────────────────────────────
值对象/ID/租户抽象              PubSoft.Core (+ PubSoft.Domain 随核心)
ASP.NET 宿主装配                PubSoft.AspNetCore
JWT 认证                        PubSoft.Authentication.Jwt.AspNetCore
权限判定                        PubSoft.Authorization
EF Core 持久化/软删/审计落库     PubSoft.EntityFrameworkCore
```

**不要装用不到的包** — 依赖面即攻击面。

## 实体契约速查

```
IMultiTenant    TenantId 缺失自动赋值 (SaveChanges 时)
IMemberScoped   MemberId 必须显式赋值 — 不自动! 守卫拒绝 null 写入 (T3)
ISoftDelete     删除自动转软删; 全局过滤器隐藏; purge 用 ExecuteDeleteAsync (T7)
IIdGenerator    NextId() → Snowflake long, ValueGenerated.Never
```

## 红线（违反 = 架构错误，不是风格问题）

- ❌ 绕过 member scope 让写入"能过" — 正确做法是显式归属
- ❌ 手写 `if (user.IsAdmin)` 权限分支 — 走位图 + 授予提供器, 无 admin bypass
- ❌ 用 `AddCurrentSubjectAccessor` 替代 `AddAuthenticatedSubjectAccessor` — 互补非替代
- ❌ 权限缓存层 — 位权限求值是纳秒级按位与, 缓存即多余复杂度
- ❌ GUID 主键 — Snowflake long 是唯一正确姿势（聚簇索引顺序插入 vs 随机页分裂）

## 验收纪律

后端交付前必须实证**拒绝面**：无 token → 401、权限不足 → 403、跨 member 读 → 空/404、
purge → SQL 物理行数为 0、审计两条管道（请求级+实体级）行数均 > 0。
从未演示过拒绝的后端是未验证的后端。

## 深入阅读（按需加载）

- `references/traps.md` — 陷阱簿 T1-T11：症状/根因/正确姿势
- `references/api-cheatsheet.md` — 精确签名速查（源码核对版）
- `references/philosophy.md` — 为什么 fail-closed 别对抗
