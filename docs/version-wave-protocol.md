---
purpose: Atomic upgrade orchestration protocol across the PubSoft base library, binary middle layers, and consumer repositories.
audience: PubSoft maintainers and downstream platform teams coordinating version waves.
owner: PubSoft maintainers
last-reviewed: 2026-11-30
---

# Version Wave Protocol

## Why this protocol exists

PubSoft is a binary dependency. Middle-layer packages (internal platform
libraries compiled against PubSoft signatures) bind those signatures into
their own binaries. When a consumer process lifts PubSoft directly while
keeping an older middle layer, NuGet nearest-wins resolution silently raises
the middle layer's declared PubSoft dependency at restore time. The build is
green because the incompatible call sites live inside the middle layer's
binary, invisible to the compiler. The failure surface is runtime-only:
`MissingMethodException` at JIT time, deep inside request paths.

Compile green does not mean JIT green. There is no safe window in which
consumers upgrade before the middle layers they depend on.

## The wave order is strict

```
1. PubSoft release published (with breaking-change manifest)
2. Middle layers recompiled against the new release and republished
3. Consumer repositories upgrade PubSoft and the middle layers together
```

Consumers must never lift PubSoft past the version their middle-layer binaries
were compiled against. If a consumer needs a newer PubSoft feature, the middle
layer republish comes first - no exceptions.

## Breaking-change manifest

Every PubSoft release publishes the machine-generated list of vanished or
changed public signatures (API compat suppressions plus ledger diff) in the
GitHub release notes. Middle-layer maintainers use the manifest to enumerate
their recompile surface before the wave starts; an empty manifest means the
wave carries no binary-compat risk for recompiled middle layers.

## Consumer-side defenses

- **Lock files**: enable `RestorePackagesWithLockFile`, commit
  `packages.lock.json`, and restore with `--locked-mode` in CI. Any transitive
  PubSoft lift then requires deliberate lock-file regeneration - the version
  change becomes a visible, reviewable diff instead of a silent restore-time
  resolution.
- **Transitive pinning**: repositories using central package management should
  enable `CentralPackageTransitivePinningEnabled` so transitive lifts are
  explicit pins rather than resolution accidents.
- **Startup probes**: wire the PubSoft binary-integrity probe into host startup
  so a mismatched middle layer fails the deployment at startup instead of
  degrading into per-request warnings.

## Mixed-version matrix testing

Before a wave rolls out, the verification matrix must include the mixed state
(consumer on new PubSoft + middle layer compiled against the previous PubSoft)
and assert that the process fails fast at startup rather than limping. The
mixed state is never a supported runtime configuration - but how it fails
determines whether a mistake is a five-minute staging fix or a silent
production incident.
