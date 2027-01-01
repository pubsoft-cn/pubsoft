---
purpose: PubSoft 框架级文档索引与 owner 地图
audience: 贡献者、集成方与评审者
owner: PubSoft maintainers
last-reviewed: 2027-01-01
---

# PubSoft 文档

[English](README.md) | **简体中文**

`docs/` 收录**跨包**的框架级设计文档；各包自身的宿主指南（注册、配置、边界）已就近放在对应包的 `src/*/PubSoft.*/README.md`（同时随 NuGet 包发布，目前以英文提供）。

## 框架级文档

- [设计原则](design-principles.zh-CN.md) — fail-closed、显式 opt-in、有界、反转依赖、AOT 策略、ambient scope 规则等贯穿全部包的规范
- [打包与发布工程](packaging.zh-CN.md) — 版本管理、Public API 基线、依赖一致性校验、隔离 consumer 验证、AOT smoke、发布门槛
- [升级说明](upgrade-notes.zh-CN.md) — 按版本记录消费方迁移摩擦：依赖底线、移除/幽灵包 id、dev/alpha 版本流、restore 陷阱（NU1102 source-mapping、NU1109、feed 抖动）
- [版本浪潮协议](version-wave-protocol.zh-CN.md) — 基座库、二进制中间层与消费仓的原子化升级编排；消费侧 lockfile 精确闭包与启动探针防线
- [Native AOT 可行性](aot-feasibility.zh-CN.md) — 上游支持面、已标注包清单、落地验证结果
- [安全模型](security-cryptography.zh-CN.md) — Security/Cryptography/AspNetCore 包边界、AEAD 包封格式、nonce/HMAC 语义
- [JWT 抗量子迁移](jwt-pqc-migration.zh-CN.md) — RS256/ML-DSA rollout 状态、AKP JWKS、平台门禁、token 尺寸规划、消费方 API 迁移
- [机器令牌密钥迁移](machine-token-key-migration.zh-CN.md) — 对称密钥编码矩阵、上线 runbook 与公开 golden vectors
- [安全与信任边界分析](security-boundary-analysis.zh-CN.md) — 外部审计：控制/责任矩阵、API 清单、优先级发现 R1-R6、宿主部署清单
- [Permission Client Scope](permission-client-scope.zh-CN.md) — `ClientCode` 权限命名空间语义（跨 Authorization/EF/ASP.NET 层）
- [宿主集成清单](host-integration-checklist.zh-CN.md) — 上线前各宿主须自测的安全边界不变量
- [文档治理](documentation-governance.zh-CN.md) — 双语文档策略：源码英文、zh-CN 经 IntelliSense 卫星管线、PUBSOFT037/038 规则
- [内部标识符扫描](internal-identifier-scanning.zh-CN.md) — 不提交 token 清单前提下配置本地 forbidden-pattern 门禁
- [本地测试迭代](local-test-iteration.zh-CN.md) — focused `dotnet test --filter` 工作流与当前 `PubSoft.Core.Tests` 拆分决策

## 包文档索引

| 层 | 包 → 指南 |
|---|---|
| 基础 | [Core](../src/core/PubSoft.Core/README.md) · [Domain](../src/core/PubSoft.Domain/README.md) · [Contracts](../src/core/PubSoft.Contracts/README.md) |
| 身份/认证 | [Authentication](../src/security/PubSoft.Authentication/README.md) · [Authentication.Jwt](../src/security/PubSoft.Authentication.Jwt/README.md)（含 [Jwt.AspNetCore](../src/security/PubSoft.Authentication.Jwt.AspNetCore/README.md)）· [OAuthProviders](../src/security/PubSoft.Authentication.OAuthProviders/README.md) · [Identity](../src/core/PubSoft.Identity/README.md) · [Authorization](../src/security/PubSoft.Authorization/README.md) · [MultiTenancy](../src/core/PubSoft.MultiTenancy/README.md) |
| 数据 | [EntityFrameworkCore](../src/platform/PubSoft.EntityFrameworkCore/README.md) · [Mapping](../src/core/PubSoft.Mapping/README.md) |
| 消息/审计 | [Messaging](../src/messaging/PubSoft.Messaging/README.md) · [Messaging.Outbox](../src/messaging/PubSoft.Messaging.Outbox/README.md) · [Messaging.Outbox.EntityFrameworkCore](../src/messaging/PubSoft.Messaging.Outbox.EntityFrameworkCore/README.md) · [Modularity](../src/platform/PubSoft.Modularity/README.md) · [Auditing](../src/platform/PubSoft.Auditing/README.md) · [Auditing.Outbox](../src/messaging/PubSoft.Auditing.Outbox/README.md) · [Auditing.EntityFrameworkCore](../src/platform/PubSoft.Auditing.EntityFrameworkCore/README.md) · [Events](../src/core/PubSoft.Events/README.md) |
| 缓存/安全 | [Caching](../src/platform/PubSoft.Caching/README.md) · [Caching.Redis](../src/platform/PubSoft.Caching.Redis/README.md) · [Security](../src/security/PubSoft.Security/README.md) · [Security.Redis](../src/security/PubSoft.Security.Redis/README.md) · [Security.EF](../src/security/PubSoft.Security.EntityFrameworkCore/README.md) · [Cryptography](../src/core/PubSoft.Cryptography/README.md) |
| 运行时 | [AspNetCore](../src/host/PubSoft.AspNetCore/README.md) · [Resilience](../src/core/PubSoft.Resilience/README.md) · [Resilience.Http](../src/platform/PubSoft.Resilience.Http/README.md) · [Scheduling](../src/platform/PubSoft.Scheduling/README.md)（[EF](../src/platform/PubSoft.Scheduling.EntityFrameworkCore/README.md) · [Http](../src/platform/PubSoft.Scheduling.Http/README.md)）· [Monitoring](../src/platform/PubSoft.Monitoring/README.md)（[Scheduling](../src/platform/PubSoft.Monitoring.Scheduling/README.md)）· [Logging](../src/core/PubSoft.Logging/README.md) · [Notifications](../src/platform/PubSoft.Notifications/README.md) · [Tokens](../src/platform/PubSoft.Tokens/README.md) · [Outbound](../src/platform/PubSoft.Outbound/README.md) |
| 测试 | [Testing](../src/testing/PubSoft.Testing/README.md) |

迁移过程文档（蓝图/状态/差距分析/发布清单）在 `internal/`（gitignore，不随开源发布）。
