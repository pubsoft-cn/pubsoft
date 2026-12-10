#!/bin/bash
# Pre-push gate mirroring .github/workflows/ci.yml step order + content governance.
# Fail fast on the same things CI fails on — never push red.
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== [0] commit-content gate =="
bash scripts/check-commit.sh

echo "== [1] internal-identifier scan (if configured) =="
if [ -n "${PUBSOFT_FORBIDDEN_PATTERNS:-}" ] && [ -f scripts/check-internal-identifiers.sh ]; then
  bash scripts/check-internal-identifiers.sh
else
  echo "  (skipped — PUBSOFT_FORBIDDEN_PATTERNS not set locally; CI runs it)"
fi

echo "== [1.5] secret scan (gitleaks, mirrors CI step) =="
# Same pinned image and arguments as .github/workflows/ci.yml - a leak found in
# CI but not locally is the exact invisible-gate failure this script exists to prevent.
if command -v docker >/dev/null 2>&1; then
  docker run --rm -v "$PWD:/repo" \
    zricethezav/gitleaks@sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f \
    git --no-banner --redact /repo
else
  echo "  (skipped - docker unavailable locally; CI runs it)"
fi

echo "== [2] format check =="
dotnet format PubSoft.sln --verify-no-changes --no-restore

echo "== [3] public API ledger drift =="
dotnet format analyzers PubSoft.sln --verify-no-changes --diagnostics RS0016 RS0017 --severity warn

echo "== [4] release build =="
dotnet build PubSoft.sln -c Release --no-restore

echo "== [4.5] pack-scheme sanity: consumer smoke restore =="
# Catches props-scope leaks (e.g. pack validation bleeding into non-shipping
# projects) that only surface when NuGet resolves the smoke graph - cheap
# restore, not the full smoke run.
for smoke in tests/PubSoft.PackageConsumerSmoke tests/PubSoft.SecurityConsumerSmoke tests/PubSoft.AotSmoke; do
  [ -d "$smoke" ] || continue
  dotnet restore "$smoke" --nologo -v q || { echo "FAIL: smoke restore broken in $smoke"; exit 1; }
done

echo "== [5] tests =="
# Mirror the CI env so integration tests never silently skip locally — a skipped
# MySQL/AMQP test here runs for real in CI, so local green would lie about push safety.
export PUBSOFT_REDIS="${PUBSOFT_REDIS:-localhost:7000}"
# The default MySQL target is an ephemeral loopback container. Disable TLS there:
# integration coverage is not a TLS test, and this bypasses a known upstream
# MySql.Data concurrent SSL-startup race. External PUBSOFT_MYSQL overrides keep
# their own TLS posture.
export PUBSOFT_MYSQL="${PUBSOFT_MYSQL:-Server=localhost;Port=3307;Database=pubsoft_test;User=root;Password=pubsoft-it;SslMode=Disabled}"
export PUBSOFT_AMQP="${PUBSOFT_AMQP:-amqp://guest:guest@localhost:5673}"
export PUBSOFT_MQTT="${PUBSOFT_MQTT:-mqtt://localhost:1883}"
dotnet test PubSoft.sln -c Release --no-restore

echo "== [6] doc drift (warn) =="
dotnet run --project tools/PubSoft.DocsTool -c Release -- --check || echo "  (drift warnings — run: dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync)"

echo "ALL GREEN — safe to push"
