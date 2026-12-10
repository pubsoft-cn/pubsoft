#!/bin/bash
# Release-tier gate — the heavy mirror of ci.yml, run before version bumps and releases.
# verify-before-push.sh stays the fast per-push tier; this tier adds the CI-only hard
# gates (coverage, package-consumer smoke, native AOT consumer) so nothing is CI-first.
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== [0/7] binary-compat baseline drift =="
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

echo "== [1/7] fast gate (format + ledger + build) =="
echo "== format =="
dotnet format PubSoft.sln --verify-no-changes --no-restore
echo "== public API ledger drift =="
dotnet format analyzers PubSoft.sln --verify-no-changes --diagnostics RS0016 RS0017 --severity warn
echo "== release build =="
dotnet build PubSoft.sln -c Release --no-restore

echo "== [2/7] tests with coverage =="
export PUBSOFT_REDIS="${PUBSOFT_REDIS:-localhost:7000}"
# The default MySQL target is an ephemeral loopback container. Disable TLS there:
# integration coverage is not a TLS test, and this bypasses a known upstream
# MySql.Data concurrent SSL-startup race. External PUBSOFT_MYSQL overrides keep
# their own TLS posture.
export PUBSOFT_MYSQL="${PUBSOFT_MYSQL:-Server=localhost;Port=3307;Database=pubsoft_test;User=root;Password=pubsoft-it;SslMode=Disabled}"
export PUBSOFT_AMQP="${PUBSOFT_AMQP:-amqp://guest:guest@localhost:5673}"
export PUBSOFT_MQTT="${PUBSOFT_MQTT:-mqtt://localhost:1883}"
rm -rf coverage-results
dotnet test PubSoft.sln --no-restore --configuration Release \
  --coverage --coverage-output-format cobertura --results-directory coverage-results

echo "== [3/7] AMQP chaos =="
# Too slow/state-mutating for the per-push gate, but appropriate for the release tier:
# it kills/restarts a dedicated broker and injects proxied network failures.
bash scripts/verify-amqp-chaos.sh

echo "== [4/7] coverage gate =="
bash scripts/check-coverage.sh

echo "== [5/7] pack =="
dotnet pack PubSoft.sln --no-restore --configuration Release

echo "== [6/7] package consumer smoke =="
bash scripts/verify-package-consumer.sh

echo "== [7/7] native AOT consumer =="
bash scripts/verify-aot-consumer.sh

echo "RELEASE GATE GREEN — safe to bump and release"
