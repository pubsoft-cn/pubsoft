---
purpose: 所有包遵循的设计原则与 fail-closed 约定
audience: 贡献者与评审者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# 设计原则

[English](design-principles.md) | **简体中文**

PubSoft 全部包共享以下规范。新包/新 API 不偏离这些原则，除非文档明确记录为例外。

## Fail-Closed 默认

无标注、未配置、解析失败、校验器缺失时**一律拒绝**而非放行：

- 权限：未声明的权限/未知模块/fail-closed evaluator 返回 401/403，不提供 admin bypass
- 范围：member scope 启用但 `MemberId` 缺失时查询匹配空集，不静默放宽
- 安全：`[RequireClientCredential]` 无注册 verifier 时 403；缺凭证与错误凭证返回相同 401（无枚举 oracle）
- 消息：未知 `MessageType`、重复 alias、payload 类型冲突在注册/查找期拒绝
- 容量：审计 collector / 通知 dedup / 进程内锁容量满时拒绝，不静默丢弃

## 显式 Opt-In，无隐式行为

- 中间件、过滤器、health endpoint、EF mapping、审计采集（IP/UA/actor）、迁移执行——全部要求宿主显式 `Add`/`Use`/`Map`
- 算法由调用方显式选择：RSA 签名与 HS256 签名是独立 API 族，无"自动选一个"，无跨算法降级
- 无程序集扫描、无运行时类型解析（`Type.GetType`）、无约定式注册——discovery 要么是显式注册，要么不存在

## 降级是契约属性

外部资源不可用时，只有契约明确允许降级才可降级；否则快速、可诊断地失败：

- Redis 故障在缓存/锁/安全存储路径原样传播——无内存兜底、无"返回 null 当 miss"的静默降级；内存实现的互斥与一致性只在进程内成立，拿它顶替分布式实现是把错误答案高速复制
- 内存默认实现的合法用途是单实例部署与测试，其有界性与进程内语义在 README 诚实标注——绝不伪装跨进程一致性
- 契约内降级的合法形态是显式声明：`ModuleOrchestrator` 只让 `Optional` 模块失败降级继续（关键模块异常原样传播），失败状态留痕可诊断；健康检查的 `Degraded` 是如实陈述而非掩码
- 吞异常由分析器机械化禁止（PUBSOFT041），豁免须逐点行内标注理由

## 有界一切

批处理、队列、缓存、collector、限流器、锁表——全部有容量上限并在满时 fail closed。所有异步 API 接受 `CancellationToken` 并传播。

## 批量优先的 API 形态

按标识操作对象的接口（键、id），在后端能摊销往返时必须提供批量方法；单条形式是特例，
绝不是唯一形式。库内部在已有批量原语处绝不循环单条调用。每个批量 API 在契约或测试中
钉死四条语义：

- **空输入是无操作**——不触达后端。
- **校验在写入前全量完成**——非法元素在任何元素落笔前拒绝整批。
- **重复元素**确定性地折叠（后写覆盖前写）而非报错，除非契约显式另作声明。
- **部分完成如实陈述**——批量 API 非事务，除非它真的是；非原子执行必须在包 README 写明。

## 反转依赖：宿主提供数据，库提供机制

库不接触凭证存储、权限存储、用户库、配置系统：

- `IOAuthChannelConfigProvider` / `IAlipayAppConfigProvider` — 凭证查询由宿主实现
- `IPermissionGrantProvider` / `IClientCredentialVerifier` / `IEncryptionKeyRing` / `IAuditSnapshotSink` — 同理
- `ITenantContext`/`IMemberScopeContext` — 库消费契约，`Ambient*` 实现是宿主可选装配

## Ambient Scope 规则（AsyncLocal）

`AmbientTenantContext`/`AmbientMemberScopeContext` 的 `Change()` 只影响**当前 async 控制流的下游**。在 callee 内 `Change` 不会回流给调用方——所以 scope 注入必须在包裹 `await next()` 的层（middleware / `IAsyncActionFilter` / `IEndpointFilter`）进行，不能在无 `next` 的 filter 里改。

## 并发与一致性原语分两层

- **lease**（时间界）：Redis/进程内锁，过期自动失效——非正确性保证
- **fencing**（单调 token）：受保护资源须校验，是正确性边界
- 乐观并发：tenant/member scope 列即 EF concurrency token
- 不提供自动续期；不提供"进程内锁当分布式锁用"的伪装

## 持久化语义如实陈述

- Outbox 投递 at-least-once；Inbox receipt 只保证同事务数据库写入，不管外部副作用
- 审计归档 export-before-delete；同 DbContext 导出时归档+删除原子，否则 at-least-once
- 保留期/归档/清理全是显式宿主调用原语，无后台自动调度

## 防线层级：消灭、提前、文档

每个误用类按三层判决，优先级递减——答案决定它的防线住在哪里：

1. **误用能否构造上不可能？** —— 类型系统、编译期分析器、框架收编机械（手写变形即风险处）。能则做：这是*消灭*。依赖注意力的纪律注定被违反。
2. **不能，能否启动期 fail-loud？** —— 启动验证器与诊断。能则做：这是*提前*——失败在 staging 显形，而不是生产流量里。
3. **都不能，才轮到文档/技能** —— 且必须诚实标记为*语义残渣*：等待类型系统/运行时能力赶上后回收的临时债，不是永久解。残渣条目须带回收注记，写明什么能力出现时它退役。

已落地的实例：`PUBSOFT039/063-066` 编译期分析器（第一层）、权限链与密钥材质的启动验证器（第二层）、宿主手写变形处的框架收编中间件/端点门控（第一层）。技能陷阱簿中的纯文档陷阱是受管理回收中的第三层残渣。

## 分层稳定性承诺

每个公开类型携带（或缺失）一个稳定性层级——按类型的破坏承诺，取代"alpha 波要么全安全要么全危险"的虚构：

- **Stable** —— 大版本内冻结，只做加性演进。依赖 Stable 是框架给出的最强承诺。
- **Preview** —— 小版本间可能变更；每次变更必须进升级注记。仍在收敛中的形态的默认层级。
- **Experimental** —— 任何波次都可能变更或消失，无弃用窗口；消费者知情 opt-in。
- **未评级** —— 无标注即无承诺。缺席的诚实读法，也是采纳爬坡期大部分形态所在的状态。

采纳按设计自叶而起：先标注无依赖的类型，再让层级沿依赖图向上爬——绝不超前标注，跑赢现实的层级还不如没有。执行靠机械而非评审：`PUBSOFT067` 拒绝 Stable 签名暴露未评级或更低层级的 PubSoft 类型（基类、接口、参数、返回值、泛型实参）；BCL 与第三方类型不在管辖内——它们的稳定性是消费者既有依赖的关切，不是本框架的分层。

## 注册扩展住在消费者的隐式命名空间

注册与中间件扩展按接收者类型放进宿主项目本就隐式导入的命名空间——`IServiceCollection`
及 DI 邻接构建器进 `Microsoft.Extensions.DependencyInjection`，应用与端点构建器进
`Microsoft.AspNetCore.Builder`。组装根目录永远不应要求 PubSoft 的 `using`：agent（或人）
写 `services.AddPubSoftXxx()` 时期望零导入即解析，因为它训练语料里每个框架都如此行事，
与这个期望作对的命名空间会直接在每次采纳时转化为编译摩擦。域类型——options、store、
业务代码消费的接口——留在各自的 `PubSoft.*` 家园；只有组装根扩展迁移。这是落位而非
美容：钻探证据显示命名空间缺失错误是全部实验臂中最大的单一摩擦类，此修复在结构上
消灭该类而不是用文档遮盖。服务与中间件混合聚合器进依赖注入命名空间；类名在同名框架
扩展类冲突处携带 `PubSoft` 前缀。

## AOT 策略

- **叶子包**（不依赖 EF Core / ASP.NET MVC / ABP）：标注 `IsAotCompatible`，IL 警告即错误，由 `tests/PubSoft.AotSmoke` 真实 `PublishAot` 验证
- 宿主-提供-类型的 STJ 点：`JsonSerializerOptions` 契约（宿主注入 source-gen context），代码内标 `UnconditionalSuppressMessage` 说明
- 库内固定类型：source-gen `JsonSerializerContext`
- 运行时类型解析路径：标 `RequiresUnreferencedCode`/`RequiresDynamicCode` 到公共 API 边界，诚实标记而非隐藏
- EF/ASP.NET/ABP 依赖包不做 AOT 妥协——上游不支持

## 安全原语的边界

- 密钥/凭证不进日志、不进异常消息
- PBKDF2 hasher 支持 `VerifyAndRehash` 透明升级；AES 只写 GCM、读旧 CBC 仅迁移用途
- 不内置任何默认密钥/默认凭证/开发后门
- 时序敏感比较用 `CryptographicOperations.FixedTimeEquals`

## 包分层

宿主组合层之下，框架是两条带而非一座塔。`BandPlacementTests` 架构门机械执行
这个秩序；新增包必须在门里做一次显式的带分类决策。

- **core 带**（`src/core/`）：纯契约与纯算法。零基础设施依赖，永不向上引用。
- **能力带**（散布在 platform/data/messaging/security 的 `PubSoft.{Area}` 包）：
  技术无关的能力契约加其机器——调度引擎、缓存抽象、outbox 调度器、权限评估。
  两条硬规则：
  - 永不引用集成带项目（提供器不得向上泄漏）；
  - 永不引用厂商/技术选择型基础设施：EF Core、Redis、AMQP/MQTT 客户端、
    数据库驱动、ASP.NET Core。
  BCL 构件与通用宿主原语族（`Microsoft.Extensions.*` 抽象、`HttpClient`/
  `IHttpClientFactory`）不是厂商基础设施，在能力带内保持合法——HTTP 是通用
  传输而非技术选型。能力包之间可以横向组合（调度消费分布式锁），只要项目图
  保持无环。
- **集成带**（`PubSoft.{Area}.{Tech}` 包及天然技术绑定的件）：一切绑定具体
  技术的实现——EF Core 持久化提供器、Redis 存储、AMQP/MQTT 传输、ASP.NET Core
  宿主集成、外部提供器 OAuth 客户端、webhook 通道。集成包可自由引用多个能力
  包——组合正是它们的职责。能力契约的实现不继承任何集成依赖：自定义 outbox
  存储或缓存提供器不会把 EF Core 或 Redis 拖进消费者的依赖图。
- **宿主带**（`PubSoft.AspNetCore*`、`PubSoft.Edge*`）：组合根。无任何包向上
  引用它们。

为什么是带而不是叠塔：能力与集成之分是唯一有消费者可见后果的区别。融合包
（契约与 EF 实现同处一包）会强迫抽象的每个消费者继承实现的基础设施——历史
上正是它制造了本秩序所消除的 data↔messaging 与 platform↔security 层纠缠。
物理 `src/{layer}/` 目录按能力域分组；带是由架构门执行的逻辑轴，与目录落位
无关。

过渡豁免列在 `BandPlacementTests` 内并标注移除波次；豁免在其底层引用消失后
继续存在时门禁报警。待独立决策的已知残留：`PubSoft.Notifications` 内的
webhook 通道（通道抽离 vs 弹性落位裁决）与 `PubSoft.Authorization` 内的 MVC
权限发现（AspNetCore 集成拆分的候选）。

## 二进制兼容纪律

PubSoft 是二进制依赖：下游中间层包按它的签名编译，而 NuGet nearest-wins
解析会静默提升传递引用。被删除或变更的公开签名不会让中间层编译失败——
它会在消费进程运行期 JIT 时、在请求路径深处爆炸。即使在 0.x alpha 列车上，
破坏性变更也受纪律约束：

- **禁止形参插入。**永不在已发布签名中插入或重排参数。只能在末尾追加可选
  参数、新增重载、或启用新方法名。
- **接口演进优先默认实现。**接口需要新能力时，新增带默认体的成员并适配到
  既有成员，使既有实现者不经修改即可继续工作。修改既有接口成员的签名会
  让所有二进制分发的实现在 JIT 时死亡。
- **一波过渡 shim。**确需二进制断裂时，旧签名以 `[Obsolete]` 转发形式保留
  一波，待下游中间层完成重编译重发后再删除。这是爆炸半径控制，不是永久
  兼容债。
- **每次破坏必须点名。**有意破坏必须提交 `CompatibilitySuppressions.xml`
  条目（否则 pack 时包验证失败）。抑制文件同时充当面向下游升级编排的
  机器可核断裂清单。
- **升级浪潮跨层原子化。**PubSoft 发布 → 中间层重编译重发 → 消费仓浪潮，
  严格按此序。消费仓先升不存在安全窗口：提升在 restore 时静默发生，故障
  面纯运行期。见 `docs/version-wave-protocol.md`。
