#!/usr/bin/env bash
# Release-tag provenance gate: the tag being published must name exactly the
# PubSoftVersion being packed, and the tag must point at the commit being built.
# This prevents the worst silent release shape: packing post-release main under
# a version number that has already been published.
set -euo pipefail
cd "$(dirname "$0")/.."

version="${1:-${GITHUB_REF_NAME#v}}"
if [ -z "$version" ]; then
  echo "FAIL: release version is empty (pass it as argv[1] or run from a tag workflow)" >&2
  exit 1
fi
props_version="$(grep -oP '(?<=<PubSoftVersion>)[^<]+' Directory.Build.props | head -1)"
if [ "$props_version" != "$version" ]; then
  echo "FAIL: tag version '$version' != PubSoftVersion '$props_version'" >&2
  echo "Bump Directory.Build.props in the release commit, or retag the intended release commit." >&2
  exit 1
fi

tag_ref="refs/tags/v$version"
if ! git rev-parse -q --verify "$tag_ref" >/dev/null; then
  echo "FAIL: release tag v$version does not exist in this checkout" >&2
  exit 1
fi
tag_commit="$(git rev-parse "$tag_ref^{commit}")"
head_commit="$(git rev-parse HEAD)"
if [ "$tag_commit" != "$head_commit" ]; then
  echo "FAIL: tag v$version points at $tag_commit but checkout HEAD is $head_commit" >&2
  echo "Never repack an existing version from a different commit; publish a new prerelease/patch version." >&2
  exit 1
fi

echo "release version gate green: v$version == PubSoftVersion == HEAD"
