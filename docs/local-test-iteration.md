---
purpose: fast local test-iteration guidance and Core.Tests split assessment
audience: contributors iterating on PubSoft tests
owner: PubSoft maintainers
last-reviewed: 2026-12-10
---

# Local test iteration

**English** | [简体中文](local-test-iteration.zh-CN.md)

Use the full gate before pushing, but do not run the full suite for every edit/build cycle.
After the first restore/build, target the owning test project and filter by test class or name:

```bash
bash scripts/with-test-dependencies.sh dotnet test tests/PubSoft.Core.Tests/PubSoft.Core.Tests.csproj -c Release \
  --no-restore --filter 'FullyQualifiedName~TestTimeProviderTests'

bash scripts/with-test-dependencies.sh dotnet test tests/PubSoft.Data.Tests/PubSoft.Data.Tests.csproj -c Release \
  --no-restore --filter 'FullyQualifiedName~AmqpInboxTests'
```

Useful filter forms:

```bash
--filter 'FullyQualifiedName~EdgeRateLimitTests'
--filter 'FullyQualifiedName~Jwt|FullyQualifiedName~ClientAssertion'
--filter 'FullyQualifiedName~Outbox&FullyQualifiedName!~Integration'
```

Quote the whole expression because `|`, `&`, and `!` are shell metacharacters.
Use `--no-restore` once dependencies are restored; use `--no-build` only when no source or
test input changed. `scripts/with-test-dependencies.sh` exports the default integration
connection variables, starts `docker-compose.test.yml` before the command, and removes the
composition afterwards. For repeated iteration, set `PUBSOFT_TEST_DEPENDENCIES_KEEP_UP=1`
and run `bash scripts/test-dependencies-down.sh` when finished; set
`PUBSOFT_TEST_DEPENDENCIES_EXTERNAL=1` when all dependencies are externally managed. AMQP
chaos tests remain opt-in through `scripts/verify-amqp-chaos.sh` rather than ordinary filtered runs.

## `PubSoft.Core.Tests` split assessment

`PubSoft.Core.Tests` currently references most production projects and contains many cross-cutting
top-level test files. Splitting it mechanically by package would create new project/solution
churn and duplicate cross-cutting fixtures, while full verification would still build the same
production project graph. The immediate feedback problem is better solved by the focused filters
above plus incremental `--no-restore` runs.

Decision for now: **do not split the project**. Reassess if measurements show test-host startup,
assembly load, or coupling — not merely project-reference count — dominates iteration time, or if
a naturally independent area already has its own fixtures and lifecycle.
