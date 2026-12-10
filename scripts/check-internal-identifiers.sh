#!/usr/bin/env bash
# Fail if tracked files contain forbidden internal identifiers.
#
# This script is intentionally pattern-free and safe to commit. The
# org-private token list must NOT be committed: embedding it in the public
# repository would itself leak the identifiers it guards against. CI and
# local runs inject the lists through the environment.
#
#   PUBSOFT_FORBIDDEN_PATTERNS                  regex (|-separated) — every tracked file
#   PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS  regex — tracked files outside tests/
#                                               (e.g. RFC1918 literals that unit tests
#                                               legitimately embed as fixtures)
#
# Keep the actual lists in the org's secret store, never in the repo.
set -euo pipefail

STRICT_PATTERNS="${PUBSOFT_FORBIDDEN_PATTERNS:-}"
NON_TEST_PATTERNS="${PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS:-}"

if [ -z "$STRICT_PATTERNS" ] && [ -z "$NON_TEST_PATTERNS" ]; then
  echo "No identifier patterns configured — nothing to scan." >&2
  echo "Set PUBSOFT_FORBIDDEN_PATTERNS (and optionally" >&2
  echo "PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS) from your org-private list." >&2
  exit 0
fi

validate_pattern() {
  local name="$1" pattern="$2"
  local status=0
  printf '' | grep -E "$pattern" >/dev/null 2>&1 || status=$?
  if [ "$status" -gt 1 ]; then
    echo "$name is not a valid POSIX extended regex; refusing to silently skip the scan." >&2
    exit 2
  fi
}
[ -z "$STRICT_PATTERNS" ] || validate_pattern PUBSOFT_FORBIDDEN_PATTERNS "$STRICT_PATTERNS"
[ -z "$NON_TEST_PATTERNS" ] || validate_pattern PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS "$NON_TEST_PATTERNS"

report_hits() {
  local patterns="$1"
  shift
  local hits scan_status=0
  hits=$(grep -lE "$patterns" -- "$@" 2>/dev/null) || scan_status=$?
  if [ "$scan_status" -gt 1 ]; then
    echo "identifier scan failed while reading tracked files; refusing to silently skip it." >&2
    exit 2
  fi
  if [ -n "$hits" ]; then
    echo "Forbidden internal identifiers found in tracked files:"
    echo "$hits" | while IFS= read -r f; do
      echo "  $f"
      grep -nE "$patterns" -- "$f" | head -3 | sed 's/^/    /'
    done
    return 1
  fi
}

mapfile -d '' files < <(git ls-files -z)
failed=0

if [ -n "$STRICT_PATTERNS" ]; then
  report_hits "$STRICT_PATTERNS" "${files[@]}" || failed=1
fi

if [ -n "$NON_TEST_PATTERNS" ]; then
  non_test_files=()
  for f in "${files[@]}"; do
    [[ "$f" == tests/* ]] || non_test_files+=("$f")
  done
  if ((${#non_test_files[@]})); then
    report_hits "$NON_TEST_PATTERNS" "${non_test_files[@]}" || failed=1
  fi
fi

if ((failed)); then
  exit 1
fi
echo "OK: no internal identifiers in tracked files"
