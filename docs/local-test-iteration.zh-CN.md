---
purpose: 本地快速测试迭代指南与 Core.Tests 拆分评估
audience: 迭代 PubSoft 测试的贡献者
owner: PubSoft 维护组
last-reviewed: 2026-12-10
---

# 本地测试迭代

push 前必须跑完整门禁，但日常编辑/验证循环不必每次全量跑。首次 restore/build 后，
优先按所属测试项目加 class/name filter：

```bash
bash scripts/with-test-dependencies.sh dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release \
  --no-restore --filter 'FullyQualifiedName~TestTimeProviderTests'

bash scripts/with-test-dependencies.sh dotnet test tests/PubSoft.Data.Tests/PubSoft.Data.Tests.csproj -c Release \
  --no-restore --filter 'FullyQualifiedName~AmqpInboxTests'
```

常用 filter：

```bash
--filter 'FullyQualifiedName~EdgeRateLimitTests'
--filter 'FullyQualifiedName~Jwt|FullyQualifiedName~ClientAssertion'
--filter 'FullyQualifiedName~Outbox&FullyQualifiedName!~Integration'
```

`|`、`&`、`!` 是 shell metacharacter，整个表达式必须加引号。依赖已恢复后用
`--no-restore`；只有源码与测试输入都没变时才用 `--no-build`。`scripts/with-test-dependencies.sh`
会导出默认集成连接变量，在命令前启动 `docker-compose.test.yml`，结束后移除 composition。
连续多轮迭代可设 `PUBSOFT_TEST_DEPENDENCIES_KEEP_UP=1`，完成后运行
`bash scripts/test-dependencies-down.sh`；全部依赖都由外部管理时设
`PUBSOFT_TEST_DEPENDENCIES_EXTERNAL=1`。AMQP chaos 测试仍通过
`scripts/verify-amqp-chaos.sh` opt-in，不进入普通 filtered run。

## `PubSoft.Core.Tests` 拆分评估

`PubSoft.Core.Tests` 当前引用多数生产项目，并包含大量跨领域顶层测试文件。按包机械拆分
会带来新的 project/solution 维护成本，并复制跨领域 fixture；完整验证仍要构建同一生产项目图。
当前反馈速度问题更适合用上面的 focused filter 与增量 `--no-restore` 解决。

现阶段决策：**暂不拆分**。如果后续测量证明 test-host startup、assembly load 或耦合——
而不仅是 project-reference 数量——主导迭代耗时，或某个领域天然拥有独立 fixture/生命周期，
再重新评估。
