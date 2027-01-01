---
purpose: 打包、版本与发布工程
audience: 贡献者与发布维护者
owner: PubSoft 维护组
last-reviewed: 2027-01-01
---

# 打包与发布工程

[English](packaging.md) | **简体中文**

## 版本与许可

- `Directory.Build.props` 统一 `PubSoftVersion`（下一个发布槽位），各 csproj 不单独写 `<Version>`；发布后记账会立刻把槽位前移，手工在主干 pack 不会重建已不可变发布的版本
- 许可证：MIT（根 `LICENSE` + `PackageLicenseExpression`）；安全联系：pubsoft@gmail.com（`SECURITY.md`）
- 每包 `src/*/PubSoft.*/README.md` 随 nupkg 发布（`PackageReadmeFile`），模块级宿主指南就近维护

## API 基线

- 全项目启用 `Microsoft.CodeAnalysis.PublicApiAnalyzers`（`src/Directory.Build.props`）
- 每包 `PublicAPI.Shipped.txt`（已发布 API）+ `PublicAPI.Unshipped.txt`（未发布新增）；新增公共符号必须播种，否则 RS0016 警告
- `RS0026`（可选参数重载）为刻意的 API 风格，项目级 NoWarn
- 每次发布打 tag 后运行 `scripts/post-release.sh`（一步完成台账轮转、验证基线 bump 与根版本下一预发布槽位前移）将 `Unshipped` 并入 `Shipped`——这才激活 RS0017：对已发布签名的删除或修改在编译期即失败，而不只是 pack 期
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

## 发布 artifact 不可变性

一个版本号只能对应一条 artifact lineage。tag workflow 先校验 tag 名等于 `PubSoftVersion` 且 tag 指向当前构建提交，再通过 `scripts/deterministic-pack-env.sh` 固定归档时间戳并归一 CI 编译器 source path，只 pack 一次，用 `scripts/verify-package-consumer.sh feed` 验证这批完全相同的预打包字节，最后只把同一批文件推到公开发布目标：nuget.org 与 GitHub Release。内部源仅用于 dev 业务验证，不是发布输入，也不是常规 release 分发目标。绝不因“补镜像/重试”在同版本下重新 pack。

发布字节的可复现边界是刻意收窄的：必须使用 `release.yml` 中钉死的精确 SDK patch 版本，从 canonical GitHub URL 克隆以保证 `origin` 是 canonical remote，detached checkout 发布 tag，再使用同一 deterministic 环境 pack。分支 checkout 可能带入 repository-branch 元数据；本地路径或其他 remote 即使 IL 完全相同，也可能改变 SourceLink/PDB/MVID 输入。`SHA256SUMS` 是上传前精确字节的 oracle。workflow 会钉 SDK patch 版本，并在发布前把已验证的 `feed/` 目录作为短保留期 Actions artifact 上传，事故恢复可以直接交接精确字节，不必赌重建。

`scripts/push-nuget-org.sh` 与 `scripts/push-internal-feed.sh` 共用 `scripts/nuget-immutable-push.py`；前者是 release 路径，后者用于内部 dev 波或显式运维的事故交接，不是常规 release 发布路径。上传任何内容前，每个包都会通过 feed 的 V3 `PackageBaseAddress` 探测：版本不存在则推送；NuGet content hash 相同则幂等成功；同号不同内容打印双方原始 SHA-256 并中止整波。这里的比较刻意使用 NuGet 包 content-hash 语义，而不是 zip 原始字节相等：nuget.org 会通过添加 `.signature.p7s` 对新上传包 repository-sign，因此发布后下载到的包即使包内容完全相同，原始字节/SHA-256 通常也不同。本地构建的未签名包，其 content hash 是 base64 SHA-512 lockfile hash；远端已签名包则使用 NuGet client 写入 lockfile 的 signature-neutral ZIP content hash。因此 `SHA256SUMS` 仍是上传前精确字节与 SBOM 对比的 provenance，不承诺从 nuget.org 下载的原始字节会有相同 SHA-256。`409`/版本已存在绝不能当作内容相等的证明。伴随 `.snupkg` 会在 feed 暴露 `SymbolPackagePublish` 资源时发布并计入 `SHA256SUMS`；但符号包不能经 flat-container 内容 hash 探测，且部分 symbol server 会覆盖重复符号包，因此已探测的 `.nupkg` content hash 仍是包身份 enforcement 点。push 包装器会拒绝混版本制品目录，并要求每个非 dev 波次在上传前通过同一 tag/版本/提交血缘门，避免本地随手 pack 的预发布制品冒充 tag 发布件离开机器。包装器会写出 `SHA256SUMS`，发布 artifact 与 SBOM 一起附带。`scripts/test-nuget-immutable-push.py` 是 localhost fake-feed 回归 harness，覆盖 multipart package/symbol 上传形态、missing/content-identical/different 内容、repository-signed 幂等重试与整波 preflight 原子性。

publish job 的验证输入从 nuget.org 还原，不信任可变的内部镜像。内部源仅用于 dev 业务验证：既不是发布事实来源，也不是常规 release 分发目标。如果该服务端同时启用 read-through mirror，消费/探测请求可能缓存 nuget.org 的 repository-signed 公开包。这种缓存不是另一次 release 发布动作；它 content hash 相同，但 raw SHA-256 通常不同于 `SHA256SUMS` 记录的未签名上传前字节，因此应按 NuGet content hash 而非 zip 原始字节相等来评估。不要假设 read-through mirror 会覆盖伴随 `.snupkg` 符号包，也不要把该缓存当作内部业务验证渠道：内部验证应使用精确 dev 波。feed 服务端必须执行同一不变量：禁止 overwrite、禁止删除后重发；事故隔离只允许有审计的 unlist。客户端脚本无法补偿一个可变服务端。同一“一个版本一条制品血缘”不变量也应适用于组织运行的其他内部包生态（npm、容器镜像等）；本仓库只把 NuGet 侧机械化，其他生态需在下游补齐等价的服务端不可变性与事故流程。内部 dev 包由 `scripts/pack-dev.sh` 打成 `<last-released-alpha>.dev.yyyymmdd.<seconds>.g<commit>[.wt].<entropy>[.label]`：高于其基底 alpha、低于下一个 alpha。禁止使用裸 `0.1.0-dev.*`——它在词法排序上高于整条 alpha 线，可能劫持内部浮动 restore。验证 dev 波次的消费方必须钉精确版本，不得浮动 `0.1.0-*`。dev pack 在未显式覆盖 `DeterministicTimestamp`/`SOURCE_DATE_EPOCH` 时故意使用打包时刻作为归档时间戳，使同源 commit 的相邻 dev 波不再复用 release 式 commit 时间戳。这降低了 MSBuild/NuGet 增量 copy 假验证概率，但不能替代 clean 验证：归档时间戳仍只是文件元数据，消费方切换波次前应清理输出树。`scripts/check-output-pubsoft-version.sh <expected-wave> <output-root>` 是可复制的诊断脚本，用于在信任测试结果前确认每份已复制 `PubSoft*.dll` 都携带期望 informational-version 前缀。

出现 NU1403 或任何 hash mismatch 时按供应链事故处理：冻结 feed 写入，保存两版 artifact 与 hash，枚举消费仓 lockfile，确认每个消费方解析到哪份内容，发布新的 prerelease/patch 作为唯一修复 artifact，范围查清后再 regenerate lockfile。不要先批量 `--force-evaluate`——那会销毁证据并给未知内容重新背书。

## 仓外 tag 预检

workflow 可以机械化 artifact 身份，但不能证明外部发布边界。推 release tag 前，维护者必须在相应控制台确认：

- nuget.org Trusted Publishing policy：owner `pubsoft-cn`、repository `pubsoft`、workflow file `release.yml`（只写文件名，不写 `.github/workflows/` 路径）、environment `release`、NuGet user `pubsoft`，且包 ownership 与该 user/organization 匹配。private repository 的 policy 初始激活窗口是 7 天；首次 NuGet login 成功后才绑定 immutable GitHub ID 并转为永久激活，因此依赖 tag workflow 前必须确认激活状态。
- GitHub `release` environment 已存在，required reviewer 配置符合预期；在内部源仅 dev 验证策略下不应配置内部源发布 secrets。审批是 job 级发布授权，不是 smoke 后确认步骤。其 deployment branch/tag policy 必须允许本次发布的 tag ref（例如显式 tag 类型 `v*` 规则，或等价的刻意策略）；branch-only 或空的 selected-ref policy 会在第一个 step 前阻断 job。
- 内部源服务端对 dev 波禁止 overwrite 与删除后重发。客户端 probe 只是检测，不能替代服务端不可变性。release workflow 不需要到该 feed 的网络路由，因为它不是 release 目标。
- 目标版本在 nuget.org 不存在。内部 read-through 缓存状态不是发布事实；若将来例外执行手工内部交接，唯一可接受的已存在版本是已证实 partial-push retry 残留且经 NuGet content hash probe 判定内容一致的版本。

## 发布阶段

- **内部验证**：`$(PubSoftVersion)` 对公开 alpha 发布携带 `-alpha.N` 后缀；内部迭代使用上文 alpha 基底 dev 流并走 `scripts/pack-dev.sh`。prerelease 包不作为稳定版出现，业务验证不会占用正式发布所需版本号。
- **公开发布**：去掉 prerelease 后缀、提升稳定版本号，仓库转公开后发往 NuGet.org。`RepositoryUrl` 已嵌入包元数据。
- **tag release 硬门**：tag 触发的 GitHub release workflow 先运行隔离 AMQP chaos job。`release` environment 是 job 级保护，因此 required reviewer 审批发生在 publish job 任何 step 之前；它是发布授权，不是对 smoke 已绿的人工确认。job 内机械顺序仍先校验 tag/版本/提交溯源、只 pack 一次、用 consumer smoke 验证完全相同 artifact、生成 SBOM 与 hash manifest、上传精确 feed 交接 artifact，然后才执行 NuGet login/push；smoke 失败时公开 push step 根本不会启动。tag 发布后运行 `scripts/post-release.sh` 轮转发布记账并把主干移入下一预发布槽位。
