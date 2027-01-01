#!/usr/bin/env bash
# Push PubSoft.* nupkgs to nuget.org with immutable-version semantics. Never touches
# non-PubSoft packages - the PubSoft.* glob is a hard guard. Existing versions are
# not blindly skipped: identical NuGet package content is idempotent success, while
# same-version different content aborts the wave as a supply-chain incident.
# Usage: NUGET_ORG_API_KEY="..." bash scripts/push-nuget-org.sh [pack_dir]
set -euo pipefail

# Dedicated var - NUGET_API_KEY is the internal-feed key; never send it to nuget.org.
: "${NUGET_ORG_API_KEY:?set NUGET_ORG_API_KEY (nuget.org key scoped to PubSoft.*)}"
PACK_DIR="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/feed}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

shopt -s nullglob
pkgs=("$PACK_DIR"/PubSoft.*.nupkg)
if ((${#pkgs[@]} == 0)); then echo "no PubSoft.*.nupkg in $PACK_DIR - run dotnet pack -o $PACK_DIR first"; exit 1; fi

# PubSoft ships lockstep waves. Refuse mixed-version directories up front so a stale
# artifact cannot silently join the wave.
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

NUGET_PUSH_API_KEY="$NUGET_ORG_API_KEY" python3 "$ROOT/scripts/nuget-immutable-push.py" \
  --feed-url "https://api.nuget.org/v3/index.json" \
  --hash-manifest "$PACK_DIR/SHA256SUMS" \
  "${pkgs[@]}"
