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
