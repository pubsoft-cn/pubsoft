#!/usr/bin/env bash
# Pack a uniquely-stamped internal dev wave. Dev versions are based on the latest
# released alpha tag and shaped as:
#   <last-alpha>.dev.yyyymmdd.<seconds>.g<commit>[.wt].<entropy>[.<label>]
# This ordering is deliberate: the wave sorts after the alpha it is built from but
# before the next alpha release. A bare dev.* prerelease sorts above alpha.* and can
# hijack floating internal restores; never use that shape for PubSoft packages.
#
# Usage: pack-dev.sh [output_dir] [label]
#   output_dir must be empty of packages; use a fresh directory per wave.
#   label - optional local-only suffix (e.g. "local1") appended to the stamp.
#           NEVER repack a wave under a stamp that was already pushed:
#           same-version different-bits is untraceable.
set -euo pipefail
OUT="${1:-feed}"
LABEL="${2:-}"
if [ -n "$LABEL" ] && { ! [[ "$LABEL" =~ ^[A-Za-z0-9]+$ ]] || [[ "$LABEL" =~ ^0[0-9]+$ ]]; }; then
  echo "label must be alphanumeric without a leading-zero numeric form (semver identifier)" >&2; exit 1
fi

BASE_VERSION="${PUBSOFT_DEV_BASE_VERSION:-}"
if [ -z "$BASE_VERSION" ]; then
  latest_tag="$(git tag -l 'v*' --sort=-v:refname 2>/dev/null | head -1 || true)"
  if [ -n "$latest_tag" ]; then
    BASE_VERSION="${latest_tag#v}"
  else
    BASE_VERSION="$(grep -oP '(?<=<PubSoftVersion>)[^<]+' Directory.Build.props | head -1)"
  fi
fi
if [ -z "$BASE_VERSION" ]; then
  echo "cannot resolve dev base version" >&2; exit 1
fi
if ! [[ "$BASE_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-[0-9A-Za-z][0-9A-Za-z.-]*$ ]]; then
  echo "dev base must be a prerelease version such as 0.1.0-alpha.34 (got '$BASE_VERSION')" >&2
  echo "stable-base internal dev ordering needs an explicit next-prerelease base; refusing to invent one" >&2
  exit 1
fi

COMMIT="$(git rev-parse --short=8 HEAD 2>/dev/null || printf 'local')"
if [ -n "$(git status --porcelain 2>/dev/null)" ]; then
  COMMIT="${COMMIT}.wt"
fi
if [ -n "${GITHUB_RUN_ID:-}" ]; then
  ENTROPY="r${GITHUB_RUN_ID}.${GITHUB_RUN_ATTEMPT:-1}"
else
  ENTROPY="x$(od -An -N4 -tx1 /dev/urandom | tr -d ' \n')"
fi
SECONDS_OF_DAY="$(( $(date -u +%s) % 86400 ))"
STAMP="$(date -u +%Y%m%d).${SECONDS_OF_DAY}.g${COMMIT}.${ENTROPY}"
[ -n "$LABEL" ] && STAMP="${STAMP}.${LABEL}"
VERSION="${BASE_VERSION}.dev.${STAMP}"
mkdir -p "$OUT"
shopt -s nullglob
existing_packages=("$OUT"/*.nupkg "$OUT"/*.snupkg)
shopt -u nullglob
if ((${#existing_packages[@]})); then
  echo "output directory '$OUT' already contains packages; use a fresh directory so stale artifacts cannot join the wave" >&2
  exit 1
fi
# Release packs pin archive timestamps to the commit for bit reproducibility. Dev waves are
# intentionally one-shot artifacts: when no reproduction override is supplied, use the pack
# time instead so adjacent validation waves cannot have identical dll timestamps and sizes.
# Otherwise MSBuild/NuGet incremental copy can keep a previous dev assembly even when the
# lockfile already names the new exact version.
if [ -z "${DeterministicTimestamp+x}" ] && [ -z "${SOURCE_DATE_EPOCH:-}" ]; then
  DeterministicTimestamp="$(date -u +%s)"
  export DeterministicTimestamp
fi
. scripts/deterministic-pack-env.sh
dotnet pack PubSoft.sln -c Release -o "$OUT" \
  -p:PubSoftStream=dev \
  -p:PubSoftDevBaseVersion="$BASE_VERSION" \
  -p:PubSoftDevStamp="$STAMP"

# The computed wave version is a claim until the physical filenames prove it. Guard the
# props/script contract mechanically so a versioning regression cannot push a wave under
# one stamp while advertising another.
shopt -s nullglob
packed_packages=("$OUT"/*.nupkg)
shopt -u nullglob
if ((${#packed_packages[@]} == 0)); then
  echo "pack produced no .nupkg artifacts in '$OUT'" >&2
  exit 1
fi
for artifact in "$OUT"/*.nupkg "$OUT"/*.snupkg; do
  [ -e "$artifact" ] || continue
  case "$artifact" in
    *".${VERSION}.nupkg"|*".${VERSION}.snupkg") ;;
    *) echo "artifact version mismatch: $(basename "$artifact") is not part of wave $VERSION" >&2; exit 1 ;;
  esac
done
echo "== wave: ${VERSION} -> $OUT"
