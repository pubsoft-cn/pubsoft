# 版本波升级纪律

> 二进制依赖的本质：编译绿 ≠ JIT 绿。版本错配的运行时爆炸点在请求路径深处，不在启动时（除非你用探针）。

## 顺序不可逆

```
1. PubSoft 发布（GitHub release 附 breaking-change manifest）
2. 中间层（内部平台库）按新基线重编译重发布
3. 业务仓同时升级 PubSoft + 中间层
```

**严禁**业务仓越过中间层编译基线直接抬 PubSoft——NuGet nearest-wins 静默抬升中间层声明的依赖，
运行时在中间层程序集深处炸 `MissingMethodException`/`TypeLoadException`。

混合状态（业务新+中间层旧）**从来不是受支持的运行配置**——但必须验证它**启动即炸**：

```csharp
// Program.cs 构建后、Run 前 — 五分钟 staging 修复 vs 静默生产事故的分水岭
app.Services.ProbeBinaryIntegrity(typeof(中间层锚点类型));
// 版本错配 → BinaryIntegrityException 终止启动
```

## 升级前必读两份

1. **GitHub release 的 breaking-change manifest**——机器生成的签名消失清单，逐条对照你的调用面
2. **`docs/upgrade-notes` 对应版本节**——行为变化（安全加固常带行为变化：限流配额/envelope 上限类
   即使非 breaking 也必须核对）与所需动作

## 锁文件纪律

`packages.lock.json` 的 diff 是**评审材料不是噪音**：
- `RestorePackagesWithLockFile=true` + CI `--locked-mode`——任何传递版本提升变成可见 diff
- 升级后逐条看传递钉版变化——CVE 修复波常经传递钉版到达

## 行为变化核对清单（每次升级）

- 限流/配额/上限类默认值变化 → 按你的流量拓扑重校准
- 启动诊断新增 warning → 清零或显式豁免，不留背景噪音
- 新增启动验证器 → staging 先跑——它在启动期拦下的东西过去是生产事故

## alpha.34 迁移 concrete 指引（安全姿态波——三个破坏动作 + 能力矩阵新族）

**alpha.34 是行为语义波，不是迁徙波**——编译面零破坏，破坏全在行为语义。
三个动作项必须逐宿主审计，跳过即埋雷：

| 变化 | 消费侧动作 |
|---|---|
| AMQP outbox `Mandatory` 默认翻 false | **先审拓扑归属再动手**：广播拓扑（消费方自声明绑定，零订阅者正常）删 `Mandatory=false` 覆盖即受益；直连拓扑（平台契约保证每个 routing key 有绑定队列）**必须显式 `Mandatory=true`**——否则不可路由事件静默丢弃。判据问的是"消息没人消费是故障还是常态"，不是"我用了 exchange" |
| 机器 token `SigningKey` 编码统一 | `Jwt:SecretKey`（验证侧）零动作；机器签发侧值若是**无前缀 base64** 编码材料必须加 `base64:` 前缀，或换用验证侧同款共享原文（推荐终态）。手工 base64 解码接线件可整段删——库内统一了 |
| dual JWT 精确 claim（不再重映射） | 访问器/授权配置改配精确线上名；**角色授权可能从"永不命中"变"命中"**——依赖角色检查永不生效的隐性安全 posture 会突然变成真实拒绝面。`Jwt:Issuer`/`Jwt:Audience` 缺失现在注册期即炸 |

**升级顺序**：升包 → 编译（应零错误——有错说明撞上了别的东西）→ **配置审计三动作** →
staging 探针 → 重点回归：机器面调用的授权命中面（角色/claim 语义变精确后第一批
实弹请求）。本波没有静默行为漂移期——每个破坏点要么编译期响要么启动期响,
唯一例外是 mandatory 翻转的行为差异只在消息路径显形。

**新能力按需采纳**（全部 additive，不采纳零成本）：

- **client 能力矩阵**（`PubSoft.ClientCapabilities` 三包族）——机器面调用方的 fail-closed
  授权基础设施：凭证在签发方注册表，能力在目标域。手搓 per-client scope 表 + 闸过滤器的
  宿主可迁移；**多副本部署必须用共享分布式缓存车道**（memory 车道限单实例——撤权传播
  是以 TTL 为上界的秒级语义，永不是即时）
- **主体吊销纪元**——密码改/账号停用/全端登出的 security-stamp 语义；每个纪元写必须配对
  `RefreshTokenFamilyService.RevokeSubjectAsync`，否则 pre-epoch refresh 链继续铸 post-epoch
  access token 架空纪元
- **审计查询端点**（`PubSoft.Auditing.AspNetCore`）+ **权限模块描述符导出**
- **配置驱动 token 凭证注册**——`AddPubSoftTokens(configuration)` 一行式替代手抄
  credential 构造块；`IIdGenerator` 装配别名感知——手工桥接行可删

## alpha.33 迁移 concrete 指引（lift 波——命名空间/包归属大迁徙）

**binary 全 break（CP0001 已登记）——必须全量重编译，不存在混合运行。**
源码侧迁移成本刻意压到最低：

| 变化 | 消费侧动作 |
|---|---|
| 注册/中间件扩展迁隐式命名空间 | **删除冗余 using**——`using PubSoft.{包名}` 为注册而写的行可整批删；迁移路径=删不是加 |
| 审计持久化迁 `PubSoft.Auditing.EntityFrameworkCore` | **csproj 加包**——`AddPubSoftEfCoreAuditPersistence`/`ConfigurePubSoftAuditPersistence`/`AuditLogRecord` 使用者必引；实体 using 改新包名 |
| 权限/数据范围/refresh族/denylist EF 提供器迁 `PubSoft.Security.EntityFrameworkCore` | 用这些提供器的 csproj 加包；类型 using 改新包名 |
| refresh 过期语义收紧 | 过期消费一律 `AlreadyConsumed`——依赖"过期可区分"的代码是臆测,契约从未承诺 |
| API 稳定性分层上线 | 升级审计分层：Stable 面跳过,集中审 Preview/Experimental 消费点 |

**迁移顺序**：先升包+加两个新包引用 → 编译 → 按 CS 错误删冗余 using/改类型 using →
启动诊断报告核读（新增 warning 清零或显式豁免）→ staging 探针。编译错误全部是响亮型,
没有静默行为漂移——这是 lift 的设计目标。
