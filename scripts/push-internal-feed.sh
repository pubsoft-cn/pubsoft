#!/usr/bin/env bash
# Push all packed PubSoft nupkgs to the internal feed with immutable-version semantics.
# Usage:   PUBSOFT_NUGET_URL="http://host:port" NUGET_API_KEY="..." bash scripts/push-internal-feed.sh [pack_dir]
# Pack first: scripts/pack-dev.sh [pack_dir] (or use an exact release-artifact
# handoff directory when deliberately operating an incident recovery; the release
# workflow itself does not publish to the internal dev-validation feed).
#
# The push is hash-aware and wave-atomic at preflight time: every package is probed
# before anything is uploaded. Missing versions are pushed; identical NuGet package
# content is an idempotent success; same-version different-content aborts the wave.
set -euo pipefail

NUGET_URL="${PUBSOFT_NUGET_URL:?set PUBSOFT_NUGET_URL (feed root or .../v3/index.json)}"
API_KEY="${NUGET_API_KEY:?set NUGET_API_KEY}"
PACK_DIR="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/feed}"
LEDGER="$PACK_DIR/.pushed-waves"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

shopt -s nullglob
pkgs=("$PACK_DIR"/PubSoft.*.nupkg)
if ((${#pkgs[@]} == 0)); then
  echo "no PubSoft.*.nupkg in $PACK_DIR - run scripts/pack-dev.sh or dotnet pack -o $PACK_DIR first" >&2
  exit 1
fi

# PubSoft ships lockstep waves. Refuse mixed-version directories up front so a stale
# artifact cannot silently join the wave and make the local audit ledger meaningless.
wave=""
for pkg in "${pkgs[@]}"; do
  base="$(basename "$pkg" .nupkg)"
  if [[ ! "$base" =~ \.([0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z][0-9A-Za-z.-]*)?)$ ]]; then
    echo "cannot parse package wave version from $(basename "$pkg")" >&2
    exit 1
  fi
  pkg_wave="${BASH_REMATCH[1]}"
  if [ -z "$wave" ]; then
    wave="$pkg_wave"
  elif [ "$pkg_wave" != "$wave" ]; then
    echo "mixed package versions in $PACK_DIR ($wave and $pkg_wave); use a fresh single-wave directory" >&2
    exit 1
  fi
done

# Release-stream pushes are tag artifacts, not ad-hoc local packs. Dev waves carry their
# own collision-proof stamp; every non-dev wave must prove that its version tag exists and
# points at this checkout before its bytes may leave the machine.
case "$wave" in
  *.dev.*) ;;
  *) bash "$ROOT/scripts/assert-release-version.sh" "$wave" ;;
esac

NUGET_PUSH_API_KEY="$API_KEY" python3 "$ROOT/scripts/nuget-immutable-push.py" \
  --feed-url "$NUGET_URL" \
  --hash-manifest "$PACK_DIR/SHA256SUMS" \
  "${pkgs[@]}"

# Audit ledger only - the remote probe above is the enforcement mechanism. Keeping
# the ledger still helps local forensics answer which waves this directory pushed.
grep -qxF "$wave" "$LEDGER" 2>/dev/null || echo "$wave" >> "$LEDGER"
