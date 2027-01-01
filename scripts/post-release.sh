#!/usr/bin/env bash
# Post-release mechanization: run right after pushing a release tag.
# Rotates API ledgers (arms RS0017 on the published surface), bumps the
# pack-validation baseline to the tag just published, and moves the root
# PubSoftVersion to the next prerelease slot. The last step is a supply-chain
# guard: after this script, an accidental pack on main can no longer recreate
# the bits of the already-immutable release under the same version. Leaves the
# edits in the working tree for review - commit as the first post-release batch.
set -euo pipefail
cd "$(dirname "$0")/.."
tag=$(git tag -l 'v*' --sort=-v:refname | head -1)
version="${tag#v}"
[ -n "$version" ] || { echo "no release tag found"; exit 1; }
# The validation baseline resolves the published packages at restore time - wait for
# nuget.org indexing before bumping, or the next CI run fails restore with NU1102.
# Every shipped package must be indexed: nuget.org indexes them independently, and a
# single-package probe passes while stragglers are still invisible to restore.
mapfile -t package_ids < <(grep -ho '<PackageId>[^<]*' src/*/*/*.csproj | sed 's/<PackageId>//' | sort -u)
echo "waiting for nuget.org to index $version (${#package_ids[@]} packages) ..."
for i in $(seq 1 90); do
  pending=0
  for id in "${package_ids[@]}"; do
    low=$(printf '%s' "$id" | tr '[:upper:]' '[:lower:]')
    curl -sf --connect-timeout 5 --max-time 15 "https://api.nuget.org/v3-flatcontainer/$low/$version/$low.$version.nupkg" -o /dev/null || pending=$((pending+1))
  done
  if [ "$pending" -eq 0 ]; then
    echo "all indexed after ~$((i*10))s"; break
  fi
  [ "$i" = 90 ] && { echo " indexing timeout ($pending packages pending) - bump manually once indexed"; exit 1; }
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

alpha = re.fullmatch(r'(\d+\.\d+\.\d+)-alpha\.(\d+)', v)
if alpha:
    next_version = f'{alpha.group(1)}-alpha.{int(alpha.group(2)) + 1}'
else:
    stable = re.fullmatch(r'(\d+)\.(\d+)\.(\d+)', v)
    if not stable:
        raise SystemExit(f'cannot derive next prerelease slot from {v}; bump PubSoftVersion manually')
    next_version = f'{stable.group(1)}.{stable.group(2)}.{int(stable.group(3)) + 1}-alpha.1'

root = 'Directory.Build.props'
s = open(root).read()
current = re.search(r'(?<=<PubSoftVersion>)[^<]+', s).group(0)
if current == v:
    s2, n = re.subn(r'(?<=<PubSoftVersion>)[^<]+', next_version, s, count=1)
    assert n == 1, 'PubSoftVersion property missing'
    open(root, 'w').write(s2)
    print(f'next development version slot: {next_version}')
elif current == next_version:
    print(f'next development version slot already present: {next_version}')
else:
    print(f'WARNING: root PubSoftVersion is {current}, neither released {v} nor expected next {next_version}; leaving unchanged')
PY
echo "review and commit: build: rotate release bookkeeping after $version"
