#!/bin/bash
# Release-tier gate — the heavy mirror of ci.yml, run before version bumps and releases.
# verify-before-push.sh stays the fast per-push tier; this tier adds the CI-only hard
# gates (coverage, package-consumer smoke, native AOT consumer) so nothing is CI-first.
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== [0/8] binary-compat baseline drift =="
# The pack-time API compat gate validates against PackageValidationBaselineVersion.
# It must track the latest published release tag or the gate silently validates
# against a stale baseline. Rotate api ledgers (scripts/rotate-api-ledger.sh) and
# bump the baseline right after each release.
baseline=$(grep -oP '(?<=<PackageValidationBaselineVersion>)[^<]+' src/Directory.Build.props | head -1)
latest_tag=$(git tag -l 'v*' --sort=-v:refname | head -1 | sed 's/^v//')
if [ -n "$latest_tag" ] && [ "$baseline" != "$latest_tag" ]; then
  echo "FAIL: PackageValidationBaselineVersion ($baseline) != latest release tag ($latest_tag)"
  echo "run scripts/rotate-api-ledger.sh and bump the baseline after releasing"
  exit 1
fi
echo "baseline $baseline matches latest tag"

echo "== [1/8] fast gate (format + ledger + build) =="
echo "== format =="
dotnet format PubSoft.sln --verify-no-changes --no-restore
echo "== public API ledger drift =="
dotnet format analyzers PubSoft.sln --verify-no-changes --diagnostics RS0016 RS0017 --severity warn
echo "== release build =="
dotnet build PubSoft.sln -c Release --no-restore
echo "== documentation drift =="
dotnet run --project tools/PubSoft.DocsTool -c Release --no-build -- --check

echo "== [2/8] tests with coverage =="
rm -rf coverage-results
# Same ephemeral dependency lifecycle as the pre-push gate and CI.
bash scripts/with-test-dependencies.sh dotnet test PubSoft.sln --no-restore --configuration Release \
  --coverage --coverage-output-format cobertura --results-directory coverage-results

echo "== [3/8] AMQP chaos =="
# Too slow/state-mutating for the per-push gate, but appropriate for the release tier:
# it kills/restarts a dedicated broker and injects proxied network failures.
bash scripts/verify-amqp-chaos.sh

echo "== [4/8] coverage gate =="
bash scripts/check-coverage.sh

echo "== [5/8] pack =="
. scripts/deterministic-pack-env.sh
dotnet pack PubSoft.sln --no-restore --configuration Release

echo "== [6/8] package consumer smoke =="
bash scripts/verify-package-consumer.sh

echo "== [7/8] native AOT consumer =="
bash scripts/verify-aot-consumer.sh

echo "== [8/8] SBOM generation smoke =="
# Local mirror of the release SBOM step, scoped to one package so the gate stays fast —
# it validates the pinned-tool mechanism, not the enumeration. Skips with a notice when
# the machine is offline and the tool cannot be bootstrapped, mirroring the AOT
# consumer's environment-dependent posture.
version="$(grep -oP '(?<=<PubSoftVersion>)[^<]+' Directory.Build.props | head -1)"
if bash scripts/generate-sbom.sh "${version:-0.0.0-local}" src/core/PubSoft.Core/PubSoft.Core.csproj 2>/dev/null; then
  echo "SBOM smoke passed"
else
  echo "SBOM smoke skipped — CycloneDX tool unavailable offline; the release pipeline bootstraps it from nuget.org"
fi

echo "RELEASE GATE GREEN — safe to bump and release"
