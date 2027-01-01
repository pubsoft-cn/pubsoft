#!/usr/bin/env bash
# Generate the breaking-change manifest for a release: public signatures that
# existed in the previous release's shipped API ledgers but no longer exist at
# HEAD. Output is markdown, grouped by package, for GitHub release notes.
# Usage: api-breaking-manifest.sh <previous-tag>   (run from repo root)
set -euo pipefail
prev="${1:?usage: api-breaking-manifest.sh <previous-tag>}"
found=0
echo "## Breaking-change manifest (vs $prev)"
echo
for shipped in $(find src -name PublicAPI.Shipped.txt -print | sort); do
  pkg=$(basename "$(dirname "$shipped")")
  # Published surface at a tag = shipped + unshipped union: rotation happens
  # post-tag, so a release tag always carries its newest API in Unshipped.
  unshipped_peer="$(dirname "$shipped")/PublicAPI.Unshipped.txt"
  old=$( { git show "$prev:$shipped" 2>/dev/null; git show "$prev:$unshipped_peer" 2>/dev/null; } | grep -vE '^(#nullable|$)' || true)
  new=$(cat "$shipped" "$unshipped_peer" 2>/dev/null | grep -vE '^(#nullable|$)' || true)
  removed=$(comm -23 <(printf '%s\n' "$old" | LC_ALL=C sort -u) <(printf '%s\n' "$new" | LC_ALL=C sort -u) || true)
  [ -z "$removed" ] && continue
  found=1
  echo "### $pkg"
  echo '```'
  printf '%s\n' "$removed"
  echo '```'
  echo
done
[ "$found" = 0 ] && echo "No vanished or changed public signatures detected. This only means recompilation is not forced by IL shape; it does not make mixed-version deployments or behavioral/schema migrations safe."
exit 0
