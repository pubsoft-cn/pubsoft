#!/usr/bin/env bash
# Post-release API ledger rotation: fold every PublicAPI.Unshipped.txt into its
# PublicAPI.Shipped.txt so removal/modification of shipped API trips RS0017 in
# the next wave. Run once after each release tag, before new feature work.
set -euo pipefail
cd "$(dirname "$0")/.."
rotated=0
for unshipped in $(fd 'PublicAPI.Unshipped.txt' src); do
  dir=$(dirname "$unshipped")
  shipped="$dir/PublicAPI.Shipped.txt"
  entries=$(grep -vE '^(#nullable|$)' "$unshipped" 2>/dev/null || true)
  [ -z "$entries" ] && continue
  mkdir -p "$dir"
  existing=$(grep -vE '^(#nullable|$)' "$shipped" 2>/dev/null || true)
  { echo '#nullable enable'; printf '%s\n%s\n' "$existing" "$entries" | grep -vE '^$' | LC_ALL=C sort -u; } > "$shipped"
  echo '#nullable enable' > "$unshipped"
  rotated=$((rotated+1))
done
echo "rotated $rotated ledger(s)"
