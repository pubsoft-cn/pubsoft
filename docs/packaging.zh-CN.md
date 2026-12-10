---
purpose: 打包、版本与发布工程
audience: 贡献者与发布维护者
owner: PubSoft 维护组
last-reviewed: 2026-12-10
---

# 打包与发布工程

[English](packaging.md) | **简体中文**

## 版本与许可

- `Directory.Build.props` 统一 `PubSoftVersion`（当前 `0.1.0-alpha.10`），各 csproj 不单独写 `<Version>`
- 许可证：MIT（根 `LICENSE` + `PackageLicenseExpression`）；安全联系：pubsoft@gmail.com（`SECURITY.md`）
- 每包 `src/*/PubSoft.*/README.md` 随 nupkg 发布（`PackageReadmeFile`），模块级宿主指南就近维护

## API 基线

- 全项目启用 `Microsoft.CodeAnalysis.PublicApiAnalyzers`（`src/Directory.Build.props`）
- 每包 `PublicAPI.Shipped.txt`（已发布 API）+ `PublicAPI.Unshipped.txt`（未发布新增）；新增公共符号必须播种，否则 RS0016 警告
- `RS0026`（可选参数重载）为刻意的 API 风格，项目级 NoWarn
- 每次发布打 tag 后运行 `scripts/post-release.sh`（一步完成台账轮转与验证基线 bump） 将 `Unshipped` 并入 `Shipped`——这才激活 RS0017：对已发布签名的删除或修改在编译期即失败，而不只是 pack 期
- pack 时包验证（`Directory.Build.props` 的 `EnablePackageValidation` + `PackageValidationBaselineVersion`）将每个产物包与 nuget.org 上一已发布版本做 diff；签名消失/变更即 pack 失败（CP000x），除非在该项目 `CompatibilitySuppressions.xml` 中豁免——alpha 列车允许破坏，但每次破坏必须在入库的抑制条目中指名，抑制文件同时充当断裂清单。每次发布后即刻将基线 bump 到新 tag；`scripts/verify-release.sh` 在基线与最新 tag 漂移时失败
- `scripts/api-breaking-manifest.sh <previous-tag>` 将消失签名清单渲染为 markdown；发布工作流将其附入 GitHub release notes 供下游升级编排

## 依赖治理

- 包依赖一致性：`src/Directory.Build.targets` 在打包时解析 nupkg 的 nuspec 并校验声明依赖与项目/包引用一致，`scripts/sync-package-deps.py` 重新生成 nuspec 元数据；这是一致性校验，不是审批白名单
- 每包有独立隔离 consumer（`tests/PubSoft.{X}ConsumerSmoke`，游离于解决方案外）：仅直接引用对应包 + 宿主显式依赖，由 `scripts/verify-package-consumer.sh` 基于本地新打包 feed 验证
- 本地交付：`dotnet pack` → 本地 feed；不下发浮版本（`latest`/`*`），新依赖选发布 ≥7 天的版本

## AOT 验证

- 叶子包见 [design-principles.md](design-principles.zh-CN.md) AOT 策略；`scripts/verify-aot-consumer.sh` 跑真实 `PublishAot` 原生发布+执行（无工具链优雅跳过，已进 CI）
- ⚠️ 增量 `PublishAot` 可能复用陈旧 native 链接——换包后必须 clean 重发验证

## CI（`.github/workflows/ci.yml`）

restore → Release 构建 → 使用 ephemeral docker-compose 集成依赖跑全量测试 → format 校验 → 打包 → 隔离 consumer → AOT smoke → gitleaks secret scan（`fetch-depth: 0`）→ 漏洞列表。高危/严重 NuGet 告警经 `NU1903`/`NU1904` warnings-as-errors 在 restore 阶段即失败。CI 不含 publish 步骤——发布需单独授权管线。

## 环境门控测试

`PUBSOFT_REDIS` / `PUBSOFT_MYSQL` 未设置时对应集成测试（`[RedisFact]`/`[MySql84Fact]`）自动跳过；覆盖 provider 只保证测过的 Redis/MySQL 场景。

## 发布阶段

- **内部验证**：`$(PubSoftVersion)` 带 `-alpha.N` 后缀。打包到 feed 目录，经消费方 `local-dev` NuGet 源接入；prerelease 包不作为稳定版出现，业务验证不会占用正式发布所需版本号。
- **公开发布**：去掉 prerelease 后缀、提升稳定版本号，仓库转公开后发往 NuGet.org。`RepositoryUrl` 已嵌入包元数据。
- **tag release 硬门**：tag 触发的 GitHub release workflow 会先运行隔离 AMQP chaos job；只有 chaos recovery 全绿，`release` environment 审批与 NuGet 发布 job 才能开始。
