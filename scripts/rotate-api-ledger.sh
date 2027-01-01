#!/usr/bin/env bash
# Post-release API ledger rotation: fold every PublicAPI.Unshipped.txt into its
# PublicAPI.Shipped.txt so removal/modification of shipped API trips RS0017 in
# the next wave. Run once after each release tag, before new feature work.
set -euo pipefail
cd "$(dirname "$0")/.."
rotated=0
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
for unshipped in $(find src -name PublicAPI.Unshipped.txt -print | sort); do
  dir=$(dirname "$unshipped")
  shipped="$dir/PublicAPI.Shipped.txt"
  all_unshipped="$tmp/unshipped.all"
  additions="$tmp/unshipped.additions"
  removals_sorted="$tmp/unshipped.removals.sorted"
  existing="$tmp/shipped.existing"
  candidates="$tmp/shipped.candidates"
  rotated_entries="$tmp/shipped.rotated"

  grep -vE '^(#nullable|$)' "$unshipped" 2>/dev/null > "$all_unshipped" || true
  [ ! -s "$all_unshipped" ] && continue
  mkdir -p "$dir"

  # PublicApiAnalyzers semantics: additive unshipped entries move to Shipped;
  # *REMOVED* entries delete their matching positive Shipped line, but the
  # removal marker itself must never be copied into Shipped.
  grep -v '^\*REMOVED\*' "$all_unshipped" > "$additions" || true
  grep '^\*REMOVED\*' "$all_unshipped" | sed 's/^\*REMOVED\*//' | LC_ALL=C sort -u > "$removals_sorted" || true
  grep -vE '^(#nullable|$)' "$shipped" 2>/dev/null | grep -v '^\*REMOVED\*' > "$existing" || true
  cat "$existing" "$additions" | LC_ALL=C sort -u > "$candidates"
  comm -23 "$candidates" "$removals_sorted" > "$rotated_entries"

  { echo '#nullable enable'; cat "$rotated_entries"; } > "$shipped"
  echo '#nullable enable' > "$unshipped"
  rotated=$((rotated+1))
done
echo "rotated $rotated ledger(s)"
