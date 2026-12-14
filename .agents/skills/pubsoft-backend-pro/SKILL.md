---
name: pubsoft-backend-pro
description: |
  Production-hardening expertise for PubSoft business backends (.NET, fail-closed).
  Use this skill when a PubSoft host goes beyond a single-instance CRUD demo: multi-replica
  deployment, distributed state, Edge gateway integration, JWT rotation posture, upgrade
  waves across a middleware hierarchy, audit retention, or production readiness wiring.

  Trigger scenarios — use when the user mentions any of:
  - 生产化, 上线, 多实例, 多副本, 负载均衡, production, multi-instance, replicas
  - Edge 网关, 边缘客户端, 移动端接入, sign key, 签名密钥, edge gateway
  - Redis nonce, 分布式状态, token denylist, refresh token family
  - 版本升级, 版本波, MissingMethodException, binary compatibility, upgrade wave
  - 审计归档, retention, outbox 幂等, readiness 探针, degraded
  - JWKS, kid 轮换, key rotation, 密钥轮换
description_zh: "PubSoft 生产化专家技能：多实例分布式状态、Edge 网关接线、版本波升级纪律、运维语义——精简版技能的生产续篇，假设 CRUD 装配已正确。"
description_en: "PubSoft production hardening skill: multi-instance distributed state, Edge gateway wiring, version-wave upgrade discipline, operational semantics — the production sequel to the lite skill."
version: 0.1.0
homepage: https://github.com/pubsoft-cn/pubsoft
license: MIT
allowed-tools: Read,Write,Bash
---

# PubSoft Backend Pro — 生产化纪律

**前置假设**：宿主已正确装配（认证/权限/member 隔离/审计双管道全绿）。
装配未达标先修正再谈生产化——wb 用户可召唤「小开」专家（其内置精简技能面向快速装配），仓库用户对照 `tests/PubSoft.PackageConsumerSmoke` 的活装配与源码自查。

## 何时必须使用本技能（任一命中即生产化议题）

- 部署副本数 > 1 — 内存状态实现全部失效（nonce/denylist/refresh/session）
- 边缘客户端经 Edge 网关接入 — 签名密钥/会话/envelope/限流一整套契约
- 升级 PubSoft 版本 — 版本波顺序不可逆，错序即运行时 MissingMethodException
- 数据进生产 — 审计 retention/归档/导出语义生效，容量语义开始咬人

## 能力域路由（按需加载 references）

| 议题 | 文件 |
|---|---|
| Edge 网关接线（签名密钥池/会话/SubCode/限流/envelope） | `references/edge-gateway.md` |
| 多实例分布式状态（Redis 四件套 + 容量语义） | `references/distributed-state.md` |
| JWT 生产姿态（JWKS/kid 轮换/诊断） | `references/security-posture.md` |
| 运维语义（readiness/审计归档/outbox 幂等/容量监控） | `references/operations.md` |
| 版本波升级纪律（顺序/探针/manifest/锁文件） | `references/version-wave.md` |

## 生产化第一原则

**单实例能跑 ≠ 多实例正确。** 内存实现是开发便利不是生产选项——跨副本的重放穿透、
会话随机失效、撤销状态分裂都是静默数据事故，且只在生产拓扑下出现。
每一处共享状态都必须显式换分布式实现，并用跨副本不变量测试证明。

## 验收纪律（生产化交付前实证）

- 同一 (nonce, timestamp, signature) 对第二实例重放 → 拒绝
- 人为构造中间层/PubSoft 版本错配 → 宿主启动即炸（不是带伤运行）
- 密钥池 Degraded 状态 → readiness 探针转 unhealthy
- denylist 写满 → 响亮异常进监控（不是静默丢撤销）
- 升级后 `packages.lock.json` diff 逐条 review 过
