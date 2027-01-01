---
purpose: packaging, versioning, and release engineering
audience: contributors and release maintainers
owner: PubSoft maintainers
last-reviewed: 2027-01-01
---

# Packaging & Release Engineering

**English** | [简体中文](packaging.zh-CN.md)

## Versioning & License

- `Directory.Build.props` owns `PubSoftVersion`, the next release slot; individual csproj files do not set `<Version>`. Post-release bookkeeping moves the slot forward immediately so a manual main-branch pack cannot recreate an immutable published version.
- License: MIT (root `LICENSE` + `PackageLicenseExpression`); security contact: pubsoft@gmail.com (`SECURITY.md`).
- Each `src/*/PubSoft.*/README.md` ships inside its nupkg (`PackageReadmeFile`); keep the module-level hosting guide next to the code.

## API Baseline

- All projects run `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`src/Directory.Build.props`).
- Per package: `PublicAPI.Shipped.txt` (released surface) + `PublicAPI.Unshipped.txt` (unreleased additions). New public symbols must be seeded or RS0016 warns.
- `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync` rebuilds and rewrites every `Unshipped.txt` from the analyzer output (handles RS0016 adds **and** RS0017 removals); `--check` verifies drift without writing — wire it into CI when the API surface should stay declared.
- `RS0026` (overloads with optional parameters) is a deliberate API style and is suppressed project-wide.
- After each release tag, run `scripts/post-release.sh` (rotates ledgers via `scripts/rotate-api-ledger.sh`, bumps the validation baseline, and moves the root version to the next prerelease slot in one step) to fold `Unshipped` into `Shipped` — this is what arms RS0017: removal or modification of a published signature fails the compile, not just the pack.
- Pack-time package validation (`EnablePackageValidation` + `PackageValidationBaselineVersion` in `Directory.Build.props`) diffs every produced package against the last published release on nuget.org. Vanished or changed signatures fail the pack (CP000x) unless suppressed in the project's `CompatibilitySuppressions.xml` — in the alpha train breaks are allowed, but every break must be named in a committed suppression entry, which doubles as the breaking-change manifest. Bump the baseline to the new tag right after each release; `scripts/verify-release.sh` fails when baseline and latest tag drift apart.
- `scripts/api-breaking-manifest.sh <previous-tag>` renders the vanished-signature list as markdown; the release workflow attaches it to the GitHub release notes for downstream upgrade orchestration.

## Dependency Governance

- Package-dependency consistency: `src/Directory.Build.targets` parses each nupkg's nuspec during pack and verifies declared dependencies match the project/package references; `scripts/sync-package-deps.py` regenerates nuspec metadata. It is a consistency check, not an approval allowlist.
- Every package has an isolated consumer (`tests/PubSoft.{X}ConsumerSmoke`, outside the solution) that references only that package plus host-declared dependencies, verified end-to-end by `scripts/verify-package-consumer.sh` against a freshly packed local feed.
- Local delivery: `dotnet pack` to a local feed. No floating versions (`latest`/`*`); prefer dependency versions published at least 7 days ago.

## AOT Verification

- Leaf packages follow the AOT policy in [design-principles.md](design-principles.md); `scripts/verify-aot-consumer.sh` performs a real `PublishAot` publish + run (skips gracefully without a native toolchain; wired into CI).
- ⚠️ Incremental `PublishAot` may reuse a stale native link — repackaging requires a clean republish to actually verify.

## CI (`.github/workflows/ci.yml`)

restore → Release build → full test suite with ephemeral docker-compose integration dependencies → format check → pack → isolated consumers → AOT smoke → gitleaks secret scan (`fetch-depth: 0`) → vulnerability listing. High/critical NuGet advisories fail at restore via `NU1903`/`NU1904` warnings-as-errors. CI contains no publish step — releases require a separately authorized pipeline.

## Environment-Gated Tests

`[RedisFact]`/`[MySql84Fact]` tests skip automatically when `PUBSOFT_REDIS`/`PUBSOFT_MYSQL` are unset. Coverage guarantees apply only to the tested Redis/MySQL scenarios.

## Release artifact immutability

One version number has exactly one artifact lineage. The tag workflow verifies that the tag name equals `PubSoftVersion` and that the tag points at the commit being built, packs once with `scripts/deterministic-pack-env.sh` (pinned archive timestamps plus CI-normalized compiler source paths), runs `scripts/verify-package-consumer.sh feed` against those exact prepacked bytes, and pushes those files only to the public release targets: nuget.org and the GitHub Release. The internal feed is dev-validation-only, not a release input or routine release distribution target. The workflow never repacks a "mirror" or "retry" copy under the same version.

Release-byte reproduction is deliberately narrow. Use the exact SDK patch version pinned in `release.yml`, clone from the canonical GitHub URL so `origin` is the canonical remote, checkout the release tag detached, and then pack with the same deterministic environment. A branch checkout can add repository-branch metadata; a local-path or otherwise different remote can change SourceLink/PDB/MVID inputs even when the IL is identical. `SHA256SUMS` is the oracle for exact pre-upload bytes. The workflow pins the SDK patch version and uploads the proven `feed/` directory as a short-retention Actions artifact before publication, so incident recovery can hand off exact bytes without relying on reconstruction.

`scripts/push-nuget-org.sh` and `scripts/push-internal-feed.sh` share `scripts/nuget-immutable-push.py`; the former is the release path, while the latter is for internal dev waves or an explicitly operated incident handoff, not routine release publication. Before anything is uploaded, every package is probed through the feed's V3 `PackageBaseAddress`: missing versions are pushed, versions with the same NuGet content hash are an idempotent success, and same-version different-content aborts the whole wave with both raw SHA-256 hashes printed. The comparison deliberately uses NuGet package content-hash semantics rather than raw zip equality: nuget.org repository-signs newly uploaded packages by adding `.signature.p7s`, so a package downloaded after publication normally has different raw bytes/SHA-256 even when its package content is identical. For locally built unsigned packages the content hash is the base64 SHA-512 lockfile hash; for signed remote packages it is the signature-neutral ZIP content hash that NuGet clients record in lockfiles. `SHA256SUMS` therefore remains provenance for the exact pre-upload bytes and SBOM comparison, not a promise that raw bytes downloaded from nuget.org will have the same SHA-256. A `409`/existing-version response is never treated as proof of content equality. Companion `.snupkg` files are published through the feed's `SymbolPackagePublish` resource when present and included in `SHA256SUMS`; they cannot be hash-probed through flat-container content, and some symbol servers overwrite duplicate symbols, so the probed `.nupkg` content hash remains the package-identity enforcement point. The push wrappers refuse mixed-version artifact directories and require every non-dev wave to pass the same tag/version/commit provenance gate before upload, so an ad-hoc local prerelease pack cannot leave the machine as if it were the tagged release. The wrappers write `SHA256SUMS`; release artifacts attach it beside the SBOMs. `scripts/test-nuget-immutable-push.py` is the localhost fake-feed regression harness for multipart package/symbol upload shape, missing/content-identical/different content, repository-signed idempotent retry, and wave-atomic preflight behavior.

The publish job restores validation inputs from nuget.org rather than a mutable internal mirror. The internal feed is dev-validation-only: it is neither release-truth input nor a routine release distribution target. If that server also performs read-through mirroring, a consumer/probe may cache nuget.org's repository-signed public packages. Such a cache is not a separate release publication act; it is content-identical but normally not raw-SHA256-identical to the unsigned pre-upload bytes in `SHA256SUMS`, so evaluate it through NuGet content hash rather than raw zip equality. Do not assume read-through mirroring covers companion `.snupkg` symbols, and do not use the cache as the internal business-validation channel: internal validation belongs to exact dev waves. The feed server must enforce the same invariant: no overwrite, no delete-and-repush, and audited unlisting only for incident isolation. Client-side scripts cannot compensate for a mutable server. The same one-version-one-artifact invariant should apply to every internal package ecosystem an organization operates (npm, container images, and similar registries); this repository mechanizes the NuGet side, while other ecosystems need equivalent server-side immutability and incident handling downstream. Internal dev packages are packed by `scripts/pack-dev.sh` as `<last-released-alpha>.dev.yyyymmdd.<seconds>.g<commit>[.wt].<entropy>[.label]`; this sorts after the alpha they derive from and before the next alpha. Never use bare `0.1.0-dev.*` stamps - they sort above the alpha line lexicographically and can hijack floating internal restores. Consumers validating a dev wave must pin its exact version rather than float `0.1.0-*`. Dev packs deliberately use pack-time archive timestamps unless `DeterministicTimestamp`/`SOURCE_DATE_EPOCH` is explicitly overridden, so adjacent dev waves from the same commit do not reuse the release-style commit timestamp. That reduces MSBuild/NuGet incremental-copy false validation, but it is not a substitute for clean validation: archive timestamps remain filesystem metadata, and consumers should clean the output tree before switching waves. `scripts/check-output-pubsoft-version.sh <expected-wave> <output-root>` is a copyable diagnostic that verifies every copied `PubSoft*.dll` really carries the expected informational-version prefix before test results are trusted.

If NU1403 or any hash mismatch appears, treat it as a supply-chain incident: freeze feed writes, preserve both artifacts and hashes, enumerate consumer lockfiles, determine which bits each consumer resolved, publish a new prerelease/patch version as the only repair artifact, then regenerate lockfiles with the scope known. Do not mass-run `--force-evaluate` first; that destroys the evidence and re-signs unknown content.

## Tag preflight outside the repository

The workflow can mechanize artifact identity, but it cannot prove the external publication boundary. Before pushing a release tag, a maintainer must verify in the respective consoles:

- nuget.org Trusted Publishing policy: owner `pubsoft-cn`, repository `pubsoft`, workflow file `release.yml` (file name only, not the `.github/workflows/` path), environment `release`, NuGet user `pubsoft`, and package ownership matching that user/organization. For a private-repository policy, the initial activation window is seven days; the first successful NuGet login binds immutable GitHub IDs and makes the policy permanent, so confirm activation before relying on the tag workflow.
- GitHub `release` environment exists with the intended required reviewers and no internal-feed publication secrets under the dev-validation-only policy. Approval is job-level publication authorization, not a post-smoke confirmation step. Its deployment branch/tag policy must allow the tag ref being released (for example an explicit tag-type `v*` rule, or an equivalent deliberate policy); a branch-only or empty selected-ref policy blocks the job before the first step.
- Internal feed server policy forbids overwrite and delete-and-repush for dev waves. Client-side probes are detection, not a substitute for server immutability. The release workflow does not require a network route to this feed because the feed is not a release target.
- The target version is absent from nuget.org. Internal read-through cache state is not release truth; if an exceptional manual internal handoff is ever operated, the only acceptable pre-existing version is the content-identical remainder of a proven partial-push retry, verified through the NuGet content hash probe.

## Release Stages

- **Internal validation**: `$(PubSoftVersion)` carries a `-alpha.N` suffix for public alpha releases. Internal iteration uses the alpha-based dev stream above through `scripts/pack-dev.sh`; prerelease packages never appear as stable, so business validation never claims a version number the public release needs.
- **Public release**: drop the prerelease suffix, bump the stable version, and publish to NuGet.org after the repository goes public. `RepositoryUrl` is already embedded in package metadata.
- **Tag release hard gates**: the tag-driven GitHub release workflow runs the isolated AMQP chaos job before the publish job. The `release` environment is job-level, so required-reviewer approval happens before any publish-job step and is publication authorization, not confirmation that smoke is already green. Inside the job the mechanical order still verifies tag/version/commit provenance, packs once, verifies the exact artifacts in consumer smoke, generates SBOMs and the hash manifest, uploads the exact feed handoff artifact, and only then performs NuGet login/push; a smoke failure means the public push steps never start. After the tag is published, `scripts/post-release.sh` rotates release bookkeeping and moves main to the next prerelease slot.
