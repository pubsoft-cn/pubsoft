---
name: pubsoft-backend-pro
description: |
  Full-lifecycle product expertise for PubSoft business backends (.NET, fail-closed): correct
  assembly, production hardening, requirement intake, and full-stack UI delivery (intake
  rendering + backend-frontend integration with mechanical seam verification) in one brain.
  Use this skill when building or hardening any PubSoft host — CRUD API assembly,
  authentication/permission/member-isolation/audit wiring, multi-tenant business backends,
  requirement intake from prototypes, UI delivery spanning intake rendering and
  backend-frontend integration (api-facts contract, phantom-zero seam verification),
  multi-replica deployment, distributed state, Edge gateway integration, upgrade waves,
  or production readiness.

  Trigger scenarios — use when the user mentions any of:
  - PubSoft, pubsoft, 后端框架, backend framework, 业务后端
  - CRUD API, admin backend, 后台系统, 管理后台, 装配, assembly
  - multi-tenant, tenant isolation, 多租户, 租户隔离
  - member scope, per-user data isolation, 用户数据隔离, 行级权限
  - permission, RBAC, bit-permission, 权限, 位权限, 权限位图
  - audit trail, audit log, 审计, 审计日志, 取证, soft delete, 软删除
  - 原型转后端, prototype to backend, PRD 实现, 需求落地, 高保真原型, 需求分析
  - 生产化, 上线, 多实例, 多副本, 负载均衡, production, multi-instance, replicas
  - 完整态微服务, DDD 分层, 多项目骨架, DbMigrator, microservice structure, solution layout
  - Edge 网关, 边缘客户端, 移动端接入, sign key, 签名密钥, edge gateway
  - Redis nonce, 分布式状态, token denylist, refresh token family
  - 版本升级, 版本波, MissingMethodException, binary compatibility, upgrade wave
  - 审计归档, retention, outbox 幂等, readiness 探针, degraded
  - JWKS, kid 轮换, key rotation, 密钥轮换
  - 管理台 UI, admin console UI, 高保真原型渲染, pixel-spec, 像素级规格, mock 数据
  - 状态矩阵, 权限三级表达, 骨架槽位, 反 AI 审美, anti-slop, design tokens
- 前后端打通, full-stack integration, api-facts, 交接棒, handoff, phantom endpoint
description_zh: "PubSoft 全周期产品技能：正确装配（认证/位权限/member 隔离/审计双管道）+ 生产化（分布式状态/Edge 网关/版本波/运维语义）+ 需求承接 + 数据保真 UI 渲染（骨架槽位/状态编码/权限表达/pixel-spec）一体——需求真值先行，fail-closed 纪律全程，机械验收锚定。"
description_en: "PubSoft full-lifecycle product skill: correct assembly (authn/bit-permissions/member isolation/audit dual-pipeline) + production hardening (distributed state/Edge gateway/upgrade waves/operations) + requirement intake + data-faithful UI rendering (skeleton slots/state encoding/permission expression/pixel-spec) in one — requirement truth first, fail-closed discipline throughout, mechanically anchored acceptance."
version: 0.3.0
homepage: https://github.com/pubsoft-cn/pubsoft
license: MIT
allowed-tools: Read,Write,Bash
---

# PubSoft Backend Pro — 全周期产品纪律

本技能是四个能力域的一体化：**正确装配**（认证/权限/member 隔离/审计双管道，从空目录到
拒绝面全绿）+ **生产化**（分布式状态/Edge 网关/版本波/运维语义）+ **需求承接**
（成熟度路由/原型抽取真值/docs 交接棒）+ **UI 渲染**（数据保真原型与管理台/pixel-spec）。
四域共享同一套 fail-closed 纪律——**框架拒绝你时，先怀疑自己**，这是使用 PubSoft 的第一原则。

**验收哲学**：一个人格为"好"负责，但"好"的判定权在脑外机械——机械预言机锚住机械维度
（编译期分析器/拒绝面实证/机器抽取交接棒/渲染五验），人锚住判断维度（需求真值/视觉质量）。
自欺只在验收靠判断的地方才可能发生；锚定机器的维度上自欺结构性无从发生。

**目标形态**：走向生产的宿主一步到位完整态多项目微服务（Domain/Application/EFCore/HttpApi/Host/DbMigrator
分层），不是"大一点的单项目 miniapi"——见 production-anatomy.md。单项目平铺只用于快速装配验证。

**需求真值先于一切架构决策**——生产化错误的东西是最贵的错误。制品不全/模糊时先走
upstream-intake 协议（引导式问答+原型抽取），规格锁定后再谈形态。

## 第零步：环境预检（写任何代码前必跑，30 秒）

```bash
python scripts/preflight.py
```

一次回答四个决定所有后续写法的问题：dotnet 版本 / nuget.org 可达性与**实际可得版本** /
该版本要钉的 EF Core 精确版本 / 平台摩擦预警（Windows/Git Bash 路径、进程管理、文件锁）。

**版本错位是常态不是异常**——nuget.org 可得版本与技能基准可能不一致。
预检报错位时禁止臆测 API：按预检输出里生成的命令行跑 ApiProbe，
反射 dump 真实签名（T2 纪律武器化）。所有与模板不符处以此为准并显式记录。

**版本单一来源规则（防漂移，维护者遵守）**：
- **基准版本号只存在于一处**：`scripts/preflight.py` 的 `SKILL_BASELINE`。
  散文文件（含本文件）禁止声明"基准是 alpha.N"——需要指代时写"技能基准"并指向 preflight。
  升版 = 改 preflight 一处 + 复验版本化断言，无第二处编辑
- `alpha.N 起/实证` 是**版本化历史断言**不是基准声明——永久携带验证版本存在，
  不随升版编辑；它们的真值衰减由 preflight 错位警告统一提示复验，不靠逐文件追
- 底层被重写的领域（如 alpha.31 审计面），旧版本负面实证必须标"未复验"——
  负面发现不当永久真理，正面行为笔记（alpha.29 起 X）可自然老化
- 工具钉版单属性集中（ApiProbe 用 `$(PubSoftVersion)`），且 canonical 用法是
  preflight 生成的命令行覆盖——版本从 nuget 现实进链路，不从编辑进文件

无 SDK 时：`curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0`，
export PATH="$HOME/.dotnet:$PATH"。镜像先验证再用——坏镜像比没镜像更糟（静默给旧版）。

## 能力域路由（按需加载，不要全量预读）

### 装配正确性域（框架应用专业度）

| 议题 | 文件 |
|---|---|
| 活陷阱簿 T1-T8（症状/根因/正确姿势，集成前必读） | `references/traps.md` |
| API 精确签名速查（源码核对版） | `references/api-cheatsheet.md` |
| 账号面装配（认证故事三态路由/login/refresh/logout/stamp 接线/反模式） | `references/identity-surface.md` |
| 装配骨架模板（**仅装配验证形态**——生产交付走完整态,见下行） | `templates/Program.cs` + `templates/DomainAndInfra.cs` + `templates/App.csproj`（包集实证配套） |
| 拒绝面验收套件（按域参数化，改 CONFIG 约 10 行即跑） | `templates/verify_invariants.py` |
| fail-closed 哲学（为什么别对抗守卫） | `references/philosophy.md` |

装配顺序、包选择决策树、实体契约速查见 `references/api-cheatsheet.md` 与陷阱簿；
装配类错配（缺 accessor/审计映射/hook 透传/权限键拼写）**不用背**——Roslyn 分析器
编译期直接报警（PUBSOFT039/063-066），启动验证器兜底，异常消息自带修法。

### 需求与上游制品域（需求收集专业度）

| 议题 | 文件 |
|---|---|
| 需求承接（成熟度路由 Flow A/B/批次切分 MVP 地基先行/原型抽取真值/docs 交接棒生成/member 边界预分类） | `references/upstream-intake.md` |
| 需求收集（提出-修正式骨架收敛/细化循环分层/反模式） | `references/requirement-collection.md` |
| 原型渲染简报模板（骨架嵌入/mock 数据规格化） | `references/prototype-request-template.md` |

### 生产化域

| 议题 | 文件 |
|---|---|
| 完整态宿主解剖（多项目骨架/依赖方向/member 隔离边界/装配签名/管道排序/自查清单） | `references/production-anatomy.md` |
| 生产调度（分布式锁/fencing token/发生点幂等/重试 opt-in） | `references/scheduling.md` |
| Edge 网关接线（签名密钥池/会话/SubCode/限流/envelope） | `references/edge-gateway.md` |
| 多实例分布式状态（Redis 四件套 + 容量语义） | `references/distributed-state.md` |
| JWT 生产姿态（JWKS/kid 轮换/诊断） | `references/security-posture.md` |
| 运维语义（readiness/审计归档/outbox 幂等/容量监控） | `references/operations.md` |
| 审计取证查错（查询服务/取证菜谱/就绪清单/TraceId 脊） | `references/audit-forensics.md` |
| 日志与可观测（PubSoft.Logging/脱敏边界/启动诊断/OTel） | `references/logging-observability.md` |
| 日用四件（缓存/领域事件/出站韧性/通知——正确性语义内建件） | `references/backend-essentials.md` |
| 加密与凭证保护（落库机密/AAD绑定/密钥轮换/迁移/签名验签/国密互操作） | `references/cryptography.md` |
| 版本波升级纪律（顺序/探针/manifest/锁文件） | `references/version-wave.md` |

### UI 渲染域（数据保真渲染专业度）

| 议题 | 文件 |
|---|---|
| UI 域全谱——两世界：需求承接界面（mock 渲染/pixel-spec）+ 打通交付（api-facts 真源/缝机械校验/React+Vite 参考栈），共享三模式纪律/反 slop/骨架三型槽位/权限三级表达/模式回流 | `references/ui-rendering.md` |
| 渲染产物机械验收（mock 纪律 grep 级五验） | `tools/check-prototype.py` |
| 表现层演进令牌三验（换肤零行为改变场景） | `tools/check_tokens.py` + ui-rendering.md 第八节 |
| 默认设计系统（无项目设计输入时的 absorbed 基线：71 令牌含值/状态三重编码/组件分级/动效 5 阶/暗色覆写——禁止现场发明） | `references/design-system-default.md` |

渲染只在以下任一命中时加载本域：高保真原型/管理台界面/前端页面生成、pixel-spec 产出、
api-facts 四槽机械填充。营销页/落地页**不是**本技能目标形态——本域服务管理台与业务前端。

### 机械验收域（跨域承重墙——任何"做完了"声称前必读）

| 议题 | 文件 |
|---|---|
| 验收家族统一规格（预言机分配/验收模式纪律/输出格式/三态终检/矩阵行为探测） | `references/acceptance.md` |
| 后端拒绝面实证 | `templates/verify_invariants.py` |
| 渲染纪律五验 | `tools/check-prototype.py` |
| api↔ui 机械 diff | `tools/handoff_diff.py` |
| 技能自检流水线（版本波/技能编辑后必跑） | `tools/selfcheck.sh` |

**自欺只在验收靠判断的地方才可能发生**——机器锚机械维度，人锚需求真值与审美，
裁断（diff 是意图还是事故）落字进证据文件 adjudication 字段。

## 何时必须切换到生产化视角（任一命中即生产化议题）

- 部署副本数 > 1 — 内存状态实现全部失效（nonce/denylist/refresh/session）
- 边缘客户端经 Edge 网关接入 — 签名密钥/会话/envelope/限流一整套契约
- 升级 PubSoft 版本 — 版本波顺序不可逆，错序即运行时 MissingMethodException
- 数据进生产 — 审计 retention/归档/导出语义生效，容量语义开始咬人

## 装配红线（违反 = 架构错误，不是风格问题）

- ❌ 生产绑定交付用 miniapi 单项目形态 — 形态门: '上生产/内部系统/多副本'任一命中=完整态多项目+controller; 模板平铺形态仅限装配验证
- ❌ 绕过 member scope 让写入"能过" — 正确做法是显式归属
- ❌ 手写 `if (user.IsAdmin)` 权限分支 — 走位图 + 授予提供器, 无 admin bypass
- ❌ 用 `AddCurrentSubjectAccessor` 替代 `AddAuthenticatedSubjectAccessor` — 互补非替代
- ❌ 权限缓存层 — 位权限求值是纳秒级按位与, 缓存即多余复杂度
- ❌ GUID 主键 — Snowflake long 是唯一正确姿势（聚簇索引顺序插入 vs 随机页分裂）
- ❌ member 隔离套到组织共享事实上 — 隔离语义=所有者可见性，台账/字典走角色×scope 权限
- ❌ 交付物只有 dev/token 当认证故事 — dev 面是验收脚手架不是登录；账号体系归属（集成/外部IdP/未定）必须显式定态，见 references/identity-surface.md
- ❌ 自写口令散列或免锁定登录 — PasswordHasher+锁定状态机是框架件，重造=安全事故预制

## 模式红线（单脑三模式，动笔前声明当前模式）

- **构建模式**：不发明 API/规格——没写的就是不做；创意姿态禁令
- **设计模式**：不发明业务事实——枚举/权限/状态机只能来自需求真值或 api-facts，编不出进未定项；保守姿态禁令
- **验收模式**：**假设你从没见过这段代码**——只认机械实证，意图不算证据；每一断言要么机器证据要么标注人审

模式渗漏双向致命：设计模式里保守渗漏=泛 AI 审美管理台，构建模式里创意渗漏=发明端点。
详见 `references/ui-rendering.md` 第〇节。

## 验收纪律（交付前实证——统一规格见 references/acceptance.md）

**任何"做完了"的声称 = 三态终检（✅就绪/🟡有保留/⬜不就绪）+ 机械证据落字。**
验收模式下**假设你从没见过这段代码**；"生产就绪"结论前必须空库生产配置实测启动。

**装配层——拒绝面实证**：无 token → 401、权限不足 → 403、跨 member 读 → 空/404、
purge → SQL 物理行数为 0、审计两条管道（请求级+实体级）行数均 > 0。
从未演示过拒绝的后端是未验证的后端。不要手搓验收脚本——`templates/verify_invariants.py`
是按域参数化的完整拒绝面套件（python urllib，免疫 Windows/Git Bash 路径坑；
每次运行生成唯一幂等键故可复跑）。验收脚本迁入仓库作可复跑资产，不是一次性消耗品。

**渲染层——机械五验+机械 diff**：`tools/check-prototype.py`（mock 集中/枚举全覆盖/
身份切换/矩阵落字/废词扫描）+ `tools/handoff_diff.py`（UI 端点引用 vs api-facts 机械比对，
幻觉端点 FAIL 终局）。

**生产层——跨副本与降级实证**：
- 同一 (nonce, timestamp, signature) 对第二实例重放 → 拒绝
- 人为构造中间层/PubSoft 版本错配 → 宿主启动即炸（不是带伤运行）
- 密钥池 Degraded 状态 → readiness 探针转 unhealthy
- denylist 写满 → 响亮异常进监控（不是静默丢撤销）
- 升级后 `packages.lock.json` diff 逐条 review 过

## 生产化首要原则

**单实例能跑 ≠ 多实例正确。** 内存实现是开发便利不是生产选项——跨副本的重放穿透、
会话随机失效、撤销状态分裂都是静默数据事故，且只在生产拓扑下出现。
每一处共享状态都必须显式换分布式实现，并用跨副本不变量测试证明。
