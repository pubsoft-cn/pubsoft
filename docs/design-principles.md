---
purpose: design principles and fail-closed conventions all packages follow
audience: contributors and reviewers
owner: PubSoft maintainers
last-reviewed: 2026-10-13
---

# Design Principles

**English** | [简体中文](design-principles.zh-CN.md)

Every `PubSoft.*` package follows these rules. New packages and APIs do not deviate without a documented exception.

## Fail-Closed Defaults

Missing annotations, absent configuration, resolution failures, and unregistered verifiers **reject** rather than allow:

- Authorization: undeclared permissions, unknown modules, and unresolved subjects yield 401/403; there is no admin bypass.
- Scoping: a member scope with `IsMemberScoped` but no `MemberId` matches an empty result set instead of silently widening.
- Security: `[RequireClientCredential]` without a registered verifier returns 403; missing and invalid credentials return the same 401 (no enumeration oracle).
- Messaging: unknown `MessageType`s, duplicate aliases, and payload-type conflicts are rejected at registration/lookup time.
- Capacity: audit collectors, notification dedup, and in-process locks reject when full — nothing is silently dropped.

## Explicit Opt-In, No Implicit Behavior

- Middleware, filters, health endpoints, EF mappings, audit capture (IP/UA/actor), and migrations all require explicit host `Add`/`Use`/`Map` calls.
- Algorithms are caller-chosen: RS256 and HS256 signing are separate API families — no automatic selection, no cross-algorithm downgrade.
- No assembly scanning, no runtime type resolution (`Type.GetType`), no convention-based registration — discovery is either explicit registration or absent.

## Degradation Is a Contract Property

When an external resource is unavailable, degradation happens only where the contract explicitly permits it; everything else fails fast and diagnosably:

- Redis failures propagate as-is through cache, lock, and security-store paths - no in-memory fallback, no silent "return null as a miss" degradation. In-process mutual exclusion and consistency hold only within one process, and substituting them for the distributed implementations replicates wrong answers at speed.
- In-memory default implementations are legitimate for single-instance deployments and tests, with their boundedness and in-process semantics honestly documented in the READMEs - never dressed up as cross-process consistency.
- The legitimate shape of in-contract degradation is explicit declaration: `ModuleOrchestrator` degrades only `Optional` modules (critical-module exceptions propagate as-is) and leaves the failure state inspectable; the health check `Degraded` status is an honest statement, not a mask.
- Exception swallowing is mechanically forbidden by analyzer (PUBSOFT041); exemptions carry per-site inline justification.

## Bounded Everything

Batches, queues, caches, collectors, rate limiters, and lock tables all carry capacity limits and fail closed when full. Every async API accepts and propagates a `CancellationToken`.

## Batch-First API Shape

Operations on objects by identity (keys, ids) provide batch methods where the backend can
amortize round trips; the single-item form is the special case, never the only form. Library
internals never loop single-item calls where a batch primitive exists. Every batch API pins four
semantics in its contract or tests:

- **Empty input is a no-op** that does not touch the backend.
- **Validation is all-or-nothing before writes** — an invalid element rejects the batch before
  any element is written.
- **Duplicate elements** collapse deterministically (last write wins) rather than erroring,
  unless the contract explicitly documents otherwise.
- **Partial completion is honest** — batch APIs are not transactional unless they truly are;
  non-atomic execution says so in the package README.

## Inversion of Control: Hosts Provide Data, the Library Provides Mechanism

The library never touches credential stores, permission stores, user databases, or the configuration system:

- `IOAuthChannelConfigProvider` / `IAlipayAppConfigProvider` — credential lookup is host-implemented
- `IPermissionGrantProvider` / `IClientCredentialVerifier` / `IEncryptionKeyRing` / `IAuditSnapshotSink` — same pattern
- `ITenantContext` / `IMemberScopeContext` — the library consumes the contracts; `Ambient*` implementations are optional host wiring

## Ambient Scope Rules (AsyncLocal)

`AmbientTenantContext`/`AmbientMemberScopeContext`'s `Change()` only affects **downstream code in the current async control flow**. A `Change` made inside an async callee never flows back to the caller frame — scope injection must therefore happen in a layer that wraps `await next()` (middleware, `IAsyncActionFilter`, `IEndpointFilter`), never in a filter without `next`.

## Concurrency Primitives in Two Layers

- **Lease** (time bound): Redis/in-process locks expire automatically — not a correctness guarantee.
- **Fencing** (monotonic token): protected resources must validate it — this is the correctness boundary.
- Optimistic concurrency: tenant/member scope columns double as EF concurrency tokens.
- No automatic lease renewal; no in-process lock masquerading as a distributed one.

## Honest Durability Semantics

- Outbox delivery is at-least-once; Inbox receipts only guarantee same-transaction database writes — external side effects need their own idempotency.
- Audit archival is export-before-delete; when the export targets the same DbContext the archive+delete commits atomically, otherwise it is at-least-once.
- Retention, archival, and cleanup are explicit host-invoked primitives — nothing schedules itself.

## Defense-Layer Hierarchy: Eliminate, Anticipate, Document

Every misuse class is judged against three layers, in descending preference — the answer determines where its defense lives:

1. **Can the misuse be made structurally impossible?** — type system, compile-time analyzers, framework-owned machinery where hand-rolled variance is the risk. If yes, build it: that is *elimination*. A discipline that depends on attention is a discipline that will be violated.
2. **If not, can it fail loud at startup?** — startup validators and diagnostics. If yes, build it: that is *anticipation* — the failure surfaces in staging, not in production traffic.
3. **If neither, documentation/skill is the last resort** — and it must be honestly marked as *semantic residue*: temporary debt awaiting the type system or runtime capabilities to catch up, not a permanent solution. Residue entries carry a reclamation note describing what capability would retire them.

Consequences already enacted: `PUBSOFT039/063-066` compile-time analyzers (layer 1), startup validators for the permission chain and key material (layer 2), framework-owned middleware/endpoint gating where hosts previously hand-rolled (layer 1). Documentation-only traps in the skill trap-book are layer-3 residue under active reclamation.

## Tiered Stability Promises

Every public type carries (or lacks) a stability tier — the per-type breakage promise replacing the fiction that an alpha wave is uniformly safe or uniformly unsafe:

- **Stable** — frozen within the major version; additive evolution only. Depending on Stable is the strongest promise the framework makes.
- **Preview** — may change between minor versions; every change lands in the upgrade notes. The default tier for surfaces still converging.
- **Experimental** — may change or disappear in any wave without a deprecation window; consumers opt in knowingly.
- **Unrated** — no annotation, no promise. The honest reading of absence, and the state most of the surface occupies while adoption climbs.

Adoption is leaf-first by design: annotate dependency-free types, then let the tier climb the dependency graph — never annotate aspirationally, because a tier that outruns reality is worse than none. Enforcement is mechanical rather than review-dependent: `PUBSOFT067` rejects a Stable signature exposing unrated or less-stable PubSoft types (base, interfaces, parameters, returns, generic arguments); BCL and third-party types are out of scope because their stability is the consumer's pre-existing dependency concern, not this framework's tiering.

## Registration Extensions Live in the Consumer's Implicit Namespaces

Registration and middleware extensions are placed by receiver type in the namespaces the
host project already imports implicitly — `Microsoft.Extensions.DependencyInjection` for
`IServiceCollection` and the DI-adjacent builders, `Microsoft.AspNetCore.Builder` for the
application and endpoint builders. The composition root must never require a PubSoft
`using`: an agent (or a human) writing `services.AddPubSoftXxx()` expects resolution with
zero imports because every framework it trained on behaves that way, and a namespace that
fights that expectation converts directly into compile friction per adoption. Domain
types — options, stores, interfaces consumed in business code — stay in their `PubSoft.*`
homes; only composition-root extensions migrate. This is placement, not cosmetics: drill
evidence showed namespace-miss errors as the largest single friction class across all
experiment arms, and the fix eliminates the class structurally rather than documenting it
away. Mixed service-and-middleware aggregators go to the dependency-injection namespace;
class names carry the `PubSoft` prefix wherever they would collide with framework
extension classes in the same namespace.

## AOT Policy

- **Leaf packages** (no EF Core / ASP.NET MVC / ABP dependencies): `IsAotCompatible`, IL warnings treated seriously, verified by the real `PublishAot` run in `tests/PubSoft.AotSmoke`.
- Host-supplied serialization types: accept `JsonSerializerOptions` (hosts inject a source-gen context) and mark `UnconditionalSuppressMessage` with justification.
- Fixed library types: source-generated `JsonSerializerContext`.
- Runtime type-resolution paths: marked `RequiresUnreferencedCode`/`RequiresDynamicCode` at the public boundary — honest, not hidden.
- EF/ASP.NET/ABP packages make no AOT compromises — upstream does not support it.

## Security Primitive Boundaries

- Keys and credentials never appear in logs or exception messages.
- The PBKDF2 hasher supports `VerifyAndRehash` for transparent upgrades; AES writes GCM only, legacy CBC is read-for-migration only.
- No built-in default keys, default credentials, or development backdoors.
- Timing-sensitive comparisons use `CryptographicOperations.FixedTimeEquals`.

## Package Layering

Beneath the host composition layer the framework is two bands, not a stack. The
`BandPlacementTests` architecture gate enforces the order mechanically; adding a
package requires a conscious band classification there.

- **Core band** (`src/core/`): pure contracts and algorithms. No infrastructure
  dependencies of any kind; never references upward.
- **Capability band** (`PubSoft.{Area}` packages across platform/data/messaging/
  security): technology-agnostic capability contracts plus their machinery -
  scheduler engine, cache abstractions, outbox dispatcher, permission
  evaluation. Two hard rules:
  - never reference an integration-band project (no upward leakage of providers);
  - never reference vendor/technology-selecting infrastructure: EF Core, Redis,
    AMQP/MQTT clients, database drivers, ASP.NET Core.
  BCL building blocks and the generic-host primitive family
  (`Microsoft.Extensions.*` abstractions, `HttpClient`/`IHttpClientFactory`) are
  not vendor infrastructure and stay legal in the capability band - HTTP is the
  universal transport, not a technology selection. Capability packages may
  compose each other horizontally (scheduling consumes distributed locks) as
  long as the project graph stays acyclic.
- **Integration band** (`PubSoft.{Area}.{Tech}` packages plus inherently
  technology-bound pieces): every implementation that binds to a specific
  technology - EF Core persistence providers, Redis stores, AMQP/MQTT
  transports, ASP.NET Core host integration, external-provider OAuth clients,
  webhook channels. Integration packages may freely reference multiple
  capability packages; that composition is their purpose. Capability contracts
  are implementable without inheriting any integration dependency - a custom
  outbox store or cache provider never drags EF Core or Redis into the
  consumer's graph.
- **Host band** (`PubSoft.AspNetCore*`, `PubSoft.Edge*`): composition roots.
  Nothing references upward into them.

Why bands instead of a stacked tower: capability-versus-integration is the only
distinction with consumer-visible consequences. A fused package (contracts and
EF implementation in one) forces every consumer of the abstraction to inherit
the implementation's infrastructure - and historically produced the
data<->messaging and platform<->security layer entanglement this order
eliminates. Physical `src/{layer}/` directories group packages by capability
domain; the band is a logical axis enforced by the architecture gate,
independent of directory placement.

Transitional exemptions are listed in `BandPlacementTests` with their removal
waves, and the gate fails when an exemption outlives its underlying reference.
Known residuals awaiting their own decisions: webhook channels inside
`PubSoft.Notifications` (channel extraction vs. resilience placement) and MVC
permission discovery inside `PubSoft.Authorization` (candidate for an
AspNetCore integration split).

## Binary Compatibility Discipline

PubSoft is a binary dependency: downstream middle-layer packages compile against
its signatures, and NuGet nearest-wins resolution lifts transitive references
silently. A removed or changed public signature does not fail the middle layer's
build - it fails at runtime JIT inside the consumer process, in the middle of
request paths. Even in the 0.x alpha train, breaking changes are governed:

- **Parameter insertion is forbidden.** Never insert or reorder parameters on a
  published signature. Append optional parameters at the end, add an overload,
  or introduce a new method name.
- **Interface evolution prefers default implementations.** When an interface
  needs a new capability, add the new member with a default body that adapts to
  the existing member, so existing implementers keep working unmodified.
  Changing the signature of an existing interface member kills every
  binary-distributed implementation at JIT time.
- **One-wave transitional shims.** When a binary break is genuinely required,
  keep the old signature for one wave as an `[Obsolete]` forwarder, and remove
  it only after downstream middle layers have been recompiled and republished.
  This is blast-radius control, not permanent compatibility debt.
- **Every break must be named.** Intentional breaks require a committed
  `CompatibilitySuppressions.xml` entry (pack-time package validation fails
  otherwise). The suppression files double as the machine-checkable
  breaking-change manifest for downstream upgrade orchestration.
- **Upgrade waves are atomic across tiers.** PubSoft release -> middle-layer
  recompile/republish -> consumer wave, in that order. There is no safe window
  in which consumers upgrade first: the lift is silent at restore time and the
  failure surface is runtime-only. See `docs/version-wave-protocol.md`.
