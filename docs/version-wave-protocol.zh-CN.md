---
purpose: PubSoft 基座库、二进制中间层与消费仓之间的原子化升级编排协议。
audience: 协调版本浪潮的 PubSoft 维护者与下游平台团队。
owner: PubSoft maintainers
last-reviewed: 2026-11-30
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
重编译面；清单为空意味着对已重编译中间层无二进制兼容风险。

## 消费侧防线

- **lock 文件**：启用 `RestorePackagesWithLockFile`、提交
  `packages.lock.json`、CI 用 `--locked-mode` restore。任何传递性 PubSoft
  提升都必须显式重生 lock 文件——版本变化成为可见可审的 diff，而非
  restore 时的静默解析。
- **传递固定**：使用中央包管理的仓库启用
  `CentralPackageTransitivePinningEnabled`，传递提升变为显式 pin 而非解析
  事故。
- **启动探针**：宿主动启动接线 PubSoft 二进制完整性探针，中间层失配在
  启动期使部署失败，而不是退化成每请求 warning。

## 混合版本矩阵测试

浪潮推出前，验证矩阵必须包含混合态（消费仓新 PubSoft + 中间层按旧版
PubSoft 编译）并断言进程在启动期快速失败而非带病跛行。混合态永远不是
受支持的运行配置——但它的失败方式决定了一次失误是 staging 五分钟的
修复，还是静默的生产事故。
