---
purpose: Atomic upgrade orchestration protocol across the PubSoft base library, binary middle layers, and consumer repositories.
audience: PubSoft maintainers and downstream platform teams coordinating version waves.
owner: PubSoft maintainers
last-reviewed: 2027-01-01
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
their recompile surface before the wave starts. An empty manifest means the
wave carries no vanished/changed public-signature recompile surface for middle
layers; it does **not** mean the wave is operationally nonbreaking. Additive
behavioral, security, schema, and deployment-topology changes can still make
mixed-version closure unsafe even when no IL signature vanishes.

## Release artifact immutability is part of the wave

A version wave is not safe merely because the version numbers advance. Every
published version must also be content-immutable: one version, one physical
artifact lineage. PubSoft release automation therefore packs once from the
tagged commit, verifies those exact artifacts in consumer smoke, probes the
target feed with NuGet content hashes before upload, and refuses same-version
different-content instead of overwriting or silently skipping it. Post-release bookkeeping moves the
main branch to the next prerelease slot immediately so an accidental pack
cannot recreate the published version. Internal dev waves use an alpha-based
`<last-alpha>.dev...` ordering; bare `0.1.0-dev.*` packages are outside the
alpha lineage because they sort above it lexicographically.

The internal feed must enforce the same rule server-side: no overwrite and no
delete-and-repush. A lock-file hash mismatch such as NU1403 is evidence, not
noise. Freeze feed writes, preserve both artifacts and hashes, enumerate the
affected consumer lockfiles, publish a new version as the repair artifact, and
only then regenerate lockfiles with full scope knowledge. See
[packaging.md](packaging.md) for the mechanical release/push gates.

## Consumer-side defenses

- **Lock files**: enable `RestorePackagesWithLockFile`, commit
  `packages.lock.json`, and restore with `--locked-mode` in CI. Any transitive
  PubSoft lift then requires deliberate lock-file regeneration - the version
  change becomes a visible, reviewable diff instead of a silent restore-time
  resolution.
- **Transitive pinning**: repositories using central package management should
  enable `CentralPackageTransitivePinningEnabled` so transitive lifts are
  explicit pins rather than resolution accidents.
- **Exact closure scan**: before rollout, scan final host lockfiles and require
  every `PubSoft.*` `resolved` entry to equal the target wave. Direct pins and
  transitive pinning reduce accidental lifts, but neither proves that the final
  transitive closure is coherent. The PubSoft repository provides
  `scripts/check-pubsoft-lockfile-closure.sh <exact-version> <repo-root>` as a
  copyable scan for this invariant.
- **Startup probes**: wire the PubSoft binary-integrity probe into host startup
  so a mismatched middle layer fails the deployment at startup instead of
  degrading into per-request warnings. The probe catches binary-shape mismatch;
  it is not evidence that an additive behavioral/schema wave is safe under
  mixed-version closure.

## Mixed-version matrix testing

Before a wave rolls out, the verification matrix must include the mixed state
(consumer on new PubSoft + middle layer compiled against the previous PubSoft)
and assert that the process fails fast at startup rather than limping. The
mixed state is never a supported runtime configuration - but how it fails
determines whether a mistake is a five-minute staging fix or a silent
production incident. For additive waves the mixed state may start cleanly
because no signature is missing; that is precisely why exact lockfile closure
must be enforced independently rather than inferred from a green startup probe.
