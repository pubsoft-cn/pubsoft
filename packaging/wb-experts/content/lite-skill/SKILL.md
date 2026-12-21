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
description_zh: "PubSoft 后端架构顾问：资深多租户架构经验凝结成册——认证、位权限、member 数据隔离、软删除、审计取证每一环如何正确落地，fail-closed 纪律逐条把关。附生产实证陷阱簿，先读避坑，写错之前就拦住。"
description_en: "PubSoft backend architecture advisor: seasoned multi-tenant architecture experience distilled — how authentication, bit-permissions, member-scoped isolation, soft-delete and audit trails are done right, with fail-closed discipline enforced at every step. Includes a production-proven trap catalog that stops mistakes before they are written."
version: 0.1.2
homepage: https://github.com/pubsoft-cn/pubsoft
license: MIT
allowed-tools: Read,Write,Bash
---

# PubSoft Backend — 正确装配业务后端

PubSoft 是 fail-closed 的显式组装框架：**能力照单全收（租户/权限/审计/软删），魔法逐条拒绝**。
没有程序集扫描、没有拦截器黑盒、没有 fail-open 便利——作为交换，每个错误都精确报出病灶。

**框架拒绝你时，先怀疑自己。** 这是使用 PubSoft 的第一原则。

## 第零步：环境预检（写任何代码前必跑，30 秒）

```bash
python scripts/preflight.py
```

一次回答四个决定所有后续写法的问题：dotnet 版本 / nuget.org 可达性与**实际可得版本** /
该版本要钉的 EF Core 精确版本 / 平台摩擦预警（Windows/Git Bash 路径、进程管理、文件锁）。

**版本错位是常态不是异常**——技能基准是 main（alpha.30 时代），nuget.org 可能更旧。
预检报错位时禁止臆测 API：把 `tools/` 里两个文件拷到空目录 `dotnet run`，
反射 dump 真实签名（T2 纪律武器化）。所有与模板不符处以此为准并显式记录。

无 SDK 时：`curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0`，
export PATH="$HOME/.dotnet:$PATH"。镜像先验证再用——坏镜像比没镜像更糟（静默给旧版）。

## ⚠️ 写代码前必读：陷阱簿

`references/traps.md` 是实证活陷阱清单，含源码级根因。**三分钟读完，避免数小时调试。**
最贵的一个：**member 不自动赋值**——tenant 自动 member 不，写 null 被守卫拒绝（设计，不是 bug）。

装配类错配（缺 accessor/审计映射/hook 透传/权限键拼写）**不用背**——Roslyn 分析器
编译期直接报警（PUBSOFT039/063-066），启动验证器兜底，异常消息自带修法。

## 装配顺序（deviation = 运行时故障）

`templates/Program.cs` 是编译实测的完整骨架，直接复制改造，不要从空文件开始。

```
1. JWT bearer     AddPubSoftJwtBearer(...)            — 对称模式必须做 kid 决策 (启动诊断盯半配置)
2. 主体解析        AddAuthenticatedSubjectAccessor("sub", issuer)   ← 权限过滤器依赖!
                    (可选) AddCurrentSubjectAccessor(dialect, issuer)  ← 富 claim 才需要
3. 租户上下文      AddPubSoftTenantContext()
4. member 环境    AmbientMemberScopeContext 注册单例 (PubSoft.Domain)
5. 审计           AddPubSoftAudit(o => 捕获标志 opt-in)   ← 自动挂载, 无需 Use
                  + AddCurrentSubjectAuditActor()
6. EF 持久化      AddPubSoftEfCoreAuditPersistence<TDbContext>()
                  + AddPubSoftAuditChangeCapture()
                  DbContext 三纪律 (违反 = 编译期 PUBSOFT063-065 报警):
                    OnModelCreating 调 ConfigurePubSoftAuditPersistence()
                    ctor 透传 ISaveChangesHook
                    base.OnModelCreating 必须先调
7. 权限           services.AddPubSoftPermissionAuthorization()   ← services 侧规范注册!
                  (注册 IPermissionGrantProvider 实现 + PermissionDefinitionRegistry)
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
IMemberScoped   MemberId 必须显式赋值 — 不自动! 守卫拒绝 null 写入 (T1)
ISoftDelete     删除自动转软删; 全局过滤器隐藏; purge 用 ExecuteDeleteAsync (T4)
IIdGenerator    NextId() → Snowflake long, ValueGenerated.Never
```

## 红线（违反 = 架构错误，不是风格问题）

- ❌ 绕过 member scope 让写入"能过" — 正确做法是显式归属
- ❌ 手写 `if (user.IsAdmin)` 权限分支 — 走位图 + 授予提供器, 无 admin bypass
- ❌ 用 `AddCurrentSubjectAccessor` 替代 `AddAuthenticatedSubjectAccessor` — 互补非替代
  (编译器会拦: 权限链 RequiresServices 配对 PUBSOFT039)
- ❌ 权限缓存层 — 位权限求值是纳秒级按位与, 缓存即多余复杂度
- ❌ GUID 主键 — Snowflake long 是唯一正确姿势（聚簇索引顺序插入 vs 随机页分裂）

## 验收纪律

后端交付前必须实证**拒绝面**：无 token → 401、权限不足 → 403、跨 member 读 → 空/404、
purge → SQL 物理行数为 0、审计两条管道（请求级+实体级）行数均 > 0。
从未演示过拒绝的后端是未验证的后端。

**不要手搓验收脚本**——`templates/verify_invariants.py` 是按域参数化的完整拒绝面套件
（python urllib，免疫 Windows/Git Bash 路径坑；每次运行生成唯一幂等键故可复跑）。
拷进 tests/ 改 CONFIG 区约 10 行即跑，覆盖：认证/权限/枚举拒绝、显式归属、跨用户隔离、
幂等重放、审计双管道、**姿态检查**（dev 端点必须环境门控——框架行为测试盖不住这层）。
验收脚本迁入仓库作可复跑资产，不是一次性消耗品。

## 何时切换增强版（任一命中即切，否则系统在说谎）

- 部署副本数 > 1（内存 nonce/denylist/session 跨副本即失效）
- 有边缘客户端经 Edge 网关接入
- 数据进入生产（审计 retention/归档/导出语义生效）
- 需要升级 PubSoft 版本（版本波顺序不可逆）
→ 召唤「老稳」专家——其内置全谱系技能已吸收本技能全部内容并叠加生产纪律；本技能内容仍是正确基础。

## 深入阅读（按需加载）

- `references/traps.md` — 活陷阱簿 T1-T5：症状/根因/正确姿势
- `references/api-cheatsheet.md` — 精确签名速查（源码核对版）
- `references/philosophy.md` — 为什么 fail-closed 别对抗
- `templates/verify_invariants.py` — 拒绝面验收套件（按域参数化）
- `scripts/preflight.py` — 环境/版本预检（开工前必跑）
- `tools/` — api-probe 反射探针项目（版本错位时 dump 真实 API 面）
