---
purpose: documentation index and ownership map for framework-level PubSoft docs
audience: contributors, integrators, and reviewers
owner: PubSoft maintainers
last-reviewed: 2027-01-01
---

# PubSoft Documentation

**English** | [简体中文](README.zh-CN.md)

`docs/` holds **cross-package**, framework-level design documents. Per-package hosting guides (registration, configuration, boundaries) live next to their package in `src/*/PubSoft.*/README.md` and ship inside each NuGet package.

## Framework-level docs

- [Design Principles](design-principles.md) — fail-closed defaults, explicit opt-in, boundedness, inversion-of-control contracts, ambient scope rules, AOT policy, package layering
- [Packaging & Release Engineering](packaging.md) — versioning, Public API baselines, dependency consistency checks, isolated-consumer verification, AOT smoke, release gates
- [Upgrade Notes](upgrade-notes.md) — per-version consumer friction: dependency floor bumps, removed/ghost package ids, dev/alpha version streams, restore pitfalls (NU1102 source-mapping, NU1109, feed jitter)
- [Version Wave Protocol](version-wave-protocol.md) — atomic upgrade orchestration across the base library, binary middle layers, and consumer repositories; consumer lock-file closure and startup-probe defenses
- [Native AOT Feasibility](aot-feasibility.md) — upstream support surface, annotated packages, verified publish results
- [Security Model](security-cryptography.md) — Security/Cryptography/AspNetCore package boundaries, AEAD envelope format, nonce/HMAC semantics
- [JWT Post-Quantum Migration](jwt-pqc-migration.md) — RS256/ML-DSA rollout states, AKP JWKS, platform gates, token-size planning, consumer API migration
- [Machine-token Key Migration](machine-token-key-migration.md) — symmetric-key encoding matrix, rollout runbook, and public golden vectors
- [Security & Trust-Boundary Analysis](security-boundary-analysis.md) — external audit: controls/responsibility matrix, API inventory, prioritized findings R1-R6, host deployment checklist
- [Permission Client Scope](permission-client-scope.md) — `ClientCode` authorization namespace semantics across Authorization/EF/ASP.NET
- [Host Integration Checklist](host-integration-checklist.md) — security-boundary invariants every host should test before production
- [Documentation Governance](documentation-governance.md) — bilingual docs policy: source English, zh-CN through the satellite IntelliSense pipeline, PUBSOFT037/038 rules
- [Internal Identifier Scanning](internal-identifier-scanning.md) — local setup for org-private forbidden-pattern gates without committing the token list
- [Local Test Iteration](local-test-iteration.md) — focused `dotnet test --filter` workflows and the current `PubSoft.Core.Tests` split decision

## Package guide index

| Layer | Packages |
|---|---|
| Foundation | [Core](../src/core/PubSoft.Core/README.md) · [Domain](../src/core/PubSoft.Domain/README.md) · [Contracts](../src/core/PubSoft.Contracts/README.md) |
| Identity & auth | [Authentication](../src/security/PubSoft.Authentication/README.md) · [Authentication.Jwt](../src/security/PubSoft.Authentication.Jwt/README.md) ([bearer](../src/security/PubSoft.Authentication.Jwt.AspNetCore/README.md)) · [OAuthProviders](../src/security/PubSoft.Authentication.OAuthProviders/README.md) · [Identity](../src/core/PubSoft.Identity/README.md) · [Authorization](../src/security/PubSoft.Authorization/README.md) · [MultiTenancy](../src/core/PubSoft.MultiTenancy/README.md) |
| Data | [EntityFrameworkCore](../src/platform/PubSoft.EntityFrameworkCore/README.md) · [Mapping](../src/core/PubSoft.Mapping/README.md) |
| Messaging & audit | [Messaging](../src/messaging/PubSoft.Messaging/README.md) · [Messaging.Outbox](../src/messaging/PubSoft.Messaging.Outbox/README.md) · [Messaging.Outbox.EntityFrameworkCore](../src/messaging/PubSoft.Messaging.Outbox.EntityFrameworkCore/README.md) · [Modularity](../src/platform/PubSoft.Modularity/README.md) · [Auditing](../src/platform/PubSoft.Auditing/README.md) · [Auditing.Outbox](../src/messaging/PubSoft.Auditing.Outbox/README.md) · [Auditing.EntityFrameworkCore](../src/platform/PubSoft.Auditing.EntityFrameworkCore/README.md) · [Events](../src/core/PubSoft.Events/README.md) |
| Caching & security | [Caching](../src/platform/PubSoft.Caching/README.md) · [Caching.Redis](../src/platform/PubSoft.Caching.Redis/README.md) · [Security](../src/security/PubSoft.Security/README.md) · [Security.Redis](../src/security/PubSoft.Security.Redis/README.md) · [Security.EF](../src/security/PubSoft.Security.EntityFrameworkCore/README.md) · [Cryptography](../src/core/PubSoft.Cryptography/README.md) |
| Runtime | [AspNetCore](../src/host/PubSoft.AspNetCore/README.md) · [Resilience](../src/core/PubSoft.Resilience/README.md) · [Resilience.Http](../src/platform/PubSoft.Resilience.Http/README.md) · [Scheduling](../src/platform/PubSoft.Scheduling/README.md) ([EF](../src/platform/PubSoft.Scheduling.EntityFrameworkCore/README.md) · [Http](../src/platform/PubSoft.Scheduling.Http/README.md)) · [Monitoring](../src/platform/PubSoft.Monitoring/README.md) ([Scheduling](../src/platform/PubSoft.Monitoring.Scheduling/README.md)) · [Logging](../src/core/PubSoft.Logging/README.md) · [Notifications](../src/platform/PubSoft.Notifications/README.md) · [Tokens](../src/platform/PubSoft.Tokens/README.md) · [Outbound](../src/platform/PubSoft.Outbound/README.md) |
| Testing | [Testing](../src/testing/PubSoft.Testing/README.md) |
