#!/bin/bash
# Pre-push gate mirroring .github/workflows/ci.yml step order + content governance.
# Fail fast on the same things CI fails on — never push red.
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== [0] commit-content gate =="
bash scripts/check-commit.sh

echo "== [1] internal-identifier scan (if configured) =="
# Auto-source the gitignored private pattern list — the documented .env mechanism
# only protects if nothing requires remembering a manual export in every shell.
if [ -f .env.pubsoft-scan ]; then
  set -a; # shellcheck disable=SC1091
  . ./.env.pubsoft-scan; set +a
fi
if [ -n "${PUBSOFT_FORBIDDEN_PATTERNS:-}" ] || [ -n "${PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS:-}" ]; then
  bash scripts/check-internal-identifiers.sh
else
  echo "  (skipped — no forbidden-pattern variables set locally; CI runs it)"
  echo "  HINT: copy docs/examples/pubsoft-forbidden-patterns.env.example to .env.pubsoft-scan"
  echo "        and fill in the org-private list — it auto-loads on every verify run."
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

echo "== [1.6] API generator script fixture gate =="
bash scripts/verify-apihandoff.sh

echo "== [1.7] immutable NuGet push guard harness =="
python3 scripts/test-nuget-immutable-push.py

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
  if ! restore_out=$(dotnet restore "$smoke" --nologo -v q 2>&1); then
    # Waves introducing brand-new PubSoft packages cannot resolve them from nuget.org
    # before the wave ships - NU1101 for a PubSoft.* id is structural, not a graph
    # defect, and the packed-consumer gates at 5.5 restore the same projects against
    # the freshly packed local feed for the real verdict. Every other failure mode
    # (props-scope leaks, non-PubSoft resolution breakage) stays fatal here.
    unexpected=$(printf '%s\n' "$restore_out" | grep -E "error" | grep -vE "error NU1101: Unable to find package PubSoft\." || true)
    if [ -n "$unexpected" ]; then
      printf '%s\n' "$restore_out"
      echo "FAIL: smoke restore broken in $smoke"
      exit 1
    fi
    echo "  (in-wave PubSoft packages unresolved from nuget.org in $smoke - expected pre-release; 5.5 closes the graph)"
  fi
done

echo "== [5] tests =="
# The wrapper mirrors CI defaults, starts the ephemeral compose dependencies, and
# removes them even when the test command fails.
bash scripts/with-test-dependencies.sh dotnet test PubSoft.sln -c Release --no-restore

echo "== [5.5] pack + packed-consumer gates (mirrors CI per-push hard gates) =="
# CI runs these on every push; without a local mirror they degrade into CI-first
# discovery (e.g. nuspec verification and package-validation API compat only fail
# inside pack, never in build/test). The consumer scripts repack internally with
# isolated caches - incremental, and the price of an honest mirror.
. scripts/deterministic-pack-env.sh
dotnet pack PubSoft.sln --no-restore --configuration Release --nologo -v q
bash scripts/verify-package-consumer.sh
bash scripts/verify-aot-consumer.sh

echo "== [6] documentation drift =="
dotnet run --project tools/PubSoft.DocsTool -c Release --no-build -- --check

echo "ALL GREEN — safe to push"
