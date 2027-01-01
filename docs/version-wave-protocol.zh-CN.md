---
purpose: PubSoft 基座库、二进制中间层与消费仓之间的原子化升级编排协议。
audience: 协调版本浪潮的 PubSoft 维护者与下游平台团队。
owner: PubSoft maintainers
last-reviewed: 2027-01-01
---

# 版本浪潮协议

## 协议存在的理由

PubSoft 是二进制依赖。中间层包（按 PubSoft 签名编译的内部平台库）把这些
签名绑进自己的二进制。当消费进程直接提升 PubSoft 而保留旧中间层时，NuGet
nearest-wins 解析会在 restore 时静默抬升中间层声明的 PubSoft 依赖。编译
是绿的，因为不兼容的调用点在中间层二进制内部，编译器根本看不见。故障面
纯运行期：JIT 时 `MissingMethodException`，在请求路径深处爆炸。

编译绿不等于 JIT 绿。消费仓先于其依赖的中间层升级，不存在安全窗口。

## 浪序严格固定

```
1. PubSoft 发布（附断裂清单）
2. 中间层按新版本重编译并重发
3. 消费仓同时升级 PubSoft 与中间层
```

消费仓永远不许把 PubSoft 升过其中间层二进制编译所依据的版本。需要更新
特性时，中间层重发在先——无例外。

## 断裂清单

每次 PubSoft 发布在 GitHub release notes 中附机器生成的消失/变更公开签名
清单（API compat 抑制文件加台账 diff）。中间层维护者在浪潮开始前用它枚举
重编译面。清单为空只意味着该 wave 对已重编译中间层没有消失/变更公开签名
造成的重编译面；它**不**意味着该 wave 在运行/部署上无破坏。additive 的
行为、安全、schema 与部署拓扑变化即使没有 IL 签名消失，也仍可能让
mixed-version closure 不安全。

## 发布 artifact 不可变性是浪潮的一部分

版本号前进并不等于浪潮安全。每个已发布版本还必须内容不可变：一个版本
只对应一条物理 artifact lineage。PubSoft 发布自动化因此在 tag 提交上只
pack 一次，用 consumer smoke 验证这同一批 artifact，上传前用 NuGet content
hash 探测目标 feed，并在同号不同内容时拒绝覆盖或静默跳过。发布后记账立刻
把主干移到下一预发布槽位，误手工 pack 不能重建已发布版本。内部 dev 波使用 alpha 基底
`<last-alpha>.dev...` 排序；裸 `0.1.0-dev.*` 因词法排序高于整条 alpha 线，
不属于 alpha 谱系。

内部源必须在服务端执行同一规则：禁止 overwrite、禁止删除后重发。
lockfile 的 NU1403 hash mismatch 是证据，不是噪声。先冻结 feed 写入，
保存两版 artifact 与 hash，枚举受影响消费仓 lockfile，发布新版本作为
唯一修复 artifact，范围查清后再 regenerate lockfile。机械发布/推送门禁见
[packaging.zh-CN.md](packaging.zh-CN.md)。

## 消费侧防线

- **lock 文件**：启用 `RestorePackagesWithLockFile`、提交
  `packages.lock.json`、CI 用 `--locked-mode` restore。任何传递性 PubSoft
  提升都必须显式重生 lock 文件——版本变化成为可见可审的 diff，而非
  restore 时的静默解析。
- **传递固定**：使用中央包管理的仓库启用
  `CentralPackageTransitivePinningEnabled`，传递提升变为显式 pin 而非解析
  事故。
- **精确闭包扫描**：rollout 前扫描最终宿主 lockfile，要求每个 `PubSoft.*`
  `resolved` 条目都等于目标 wave。direct pin 与传递固定能减少误升，但都
  不能证明最终传递闭包一致。PubSoft 仓库提供可复制扫描脚本
  `scripts/check-pubsoft-lockfile-closure.sh <exact-version> <repo-root>`
  来执法该不变量。
- **启动探针**：宿主启动接线 PubSoft 二进制完整性探针，中间层失配在
  启动期使部署失败，而不是退化成每请求 warning。探针捕获的是二进制形状
  失配；它不是 additive 行为/schema wave 在 mixed-version closure 下安全
  的证据。

## 混合版本矩阵测试

浪潮推出前，验证矩阵必须包含混合态（消费仓新 PubSoft + 中间层按旧版
PubSoft 编译）并断言进程在启动期快速失败而非带病跛行。混合态永远不是
受支持的运行配置——但它的失败方式决定了一次失误是 staging 五分钟的
修复，还是静默的生产事故。additive wave 的混合态可能因为不缺签名而干净
启动；正因如此，精确 lockfile closure 必须独立执法，不能从启动探针变绿
反推出来。
