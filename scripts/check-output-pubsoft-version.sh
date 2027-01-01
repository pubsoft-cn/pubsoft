#!/usr/bin/env bash
# Verify that copied PubSoft assemblies really carry the informational version named by a
# lockfile/validation wave. This catches MSBuild incremental-copy false validation when two
# dev assemblies have the same size and timestamp but different informational versions.
#
# Usage: check-output-pubsoft-version.sh <expected-version-prefix> <output-root>
# Example: check-output-pubsoft-version.sh 0.1.0-alpha.34.dev.20261231.40674 ./bin
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "usage: $0 <expected-version-prefix> <output-root>" >&2
  exit 2
fi

EXPECTED="$1"
ROOT="$2"
if [ -z "$EXPECTED" ]; then
  echo "expected version prefix must not be empty" >&2
  exit 2
fi
if [ ! -d "$ROOT" ]; then
  echo "output root '$ROOT' does not exist" >&2
  exit 2
fi

found=0
mismatches=0
while IFS= read -r -d '' assembly; do
  found=$((found + 1))
  if grep -aFq "$EXPECTED" "$assembly"; then
    printf 'ok       %s\n' "$assembly"
  else
    printf 'MISMATCH %s (missing informational version prefix %s)\n' "$assembly" "$EXPECTED" >&2
    mismatches=$((mismatches + 1))
  fi
done < <(find "$ROOT" -type f -name 'PubSoft*.dll' -print0 | sort -z)

if [ "$found" -eq 0 ]; then
  echo "no PubSoft*.dll found under '$ROOT'" >&2
  exit 2
fi
if [ "$mismatches" -ne 0 ]; then
  echo "$mismatches of $found PubSoft assemblies do not carry expected informational version prefix '$EXPECTED'" >&2
  echo "clean the output tree and rebuild; do not trust incremental copy for dev-wave validation" >&2
  exit 1
fi

echo "all $found PubSoft assemblies carry informational version prefix '$EXPECTED'"
