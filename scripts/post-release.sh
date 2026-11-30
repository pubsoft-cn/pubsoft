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
