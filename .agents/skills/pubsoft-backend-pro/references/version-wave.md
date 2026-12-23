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
