#!/usr/bin/env bash
# Post-release mechanization: run right after pushing a release tag.
# Rotates API ledgers (arms RS0017 on the published surface) and bumps the
# pack-validation baseline to the tag just published. Leaves the edits in the
# working tree for review - commit as the first post-release batch.
set -euo pipefail
cd "$(dirname "$0")/.."
tag=$(git tag -l 'v*' --sort=-v:refname | head -1)
version="${tag#v}"
[ -n "$version" ] || { echo "no release tag found"; exit 1; }
# The validation baseline resolves the published package at restore time - wait for
# nuget.org indexing before bumping, or the next CI run fails restore with NU1102.
echo "waiting for nuget.org to index $version ..."
for i in $(seq 1 60); do
  if curl -sf "https://api.nuget.org/v3-flatcontainer/pubsoft.core/$version/pubsoft.core.$version.nupkg" -o /dev/null; then
    echo "indexed after ~$((i*10))s"; break
  fi
  [ "$i" = 60 ] && { echo " indexing timeout - bump manually once indexed"; exit 1; }
  sleep 10
done
bash scripts/rotate-api-ledger.sh
python3 - "$version" <<'PY'
import sys, re
v = sys.argv[1]
p = 'src/Directory.Build.props'
s = open(p).read()
s2, n = re.subn(r'(?<=<PackageValidationBaselineVersion>)[^<]+', v, s, count=1)
assert n == 1, 'baseline property missing'
open(p, 'w').write(s2)
print(f'baseline bumped to {v}')
PY
echo "review and commit: build: rotate api ledgers and bump validation baseline to $version"
