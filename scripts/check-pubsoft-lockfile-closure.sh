#!/usr/bin/env bash
# Verify that every PubSoft.* dependency resolved by NuGet lockfiles belongs to
# one exact wave. Direct pins alone do not prove the transitive closure is coherent.
# Usage: check-pubsoft-lockfile-closure.sh <expected-version> [root ...]
set -euo pipefail

expected="${1:?usage: check-pubsoft-lockfile-closure.sh <expected-version> [root ...]}"
shift
if [ "$#" -eq 0 ]; then
  set -- .
fi

python3 - "$expected" "$@" <<'PY'
import json
import os
import sys
from pathlib import Path

expected = sys.argv[1]
roots = [Path(arg) for arg in sys.argv[2:]]
skip_dirs = {".git", ".hg", ".svn", ".vs", ".idea", "bin", "obj", "node_modules"}
lockfiles: list[Path] = []
for root in roots:
    if root.is_file() and root.name == "packages.lock.json":
        lockfiles.append(root)
        continue
    if not root.exists():
        print(f"missing scan root: {root}", file=sys.stderr)
        sys.exit(2)
    for current, dirs, files in os.walk(root):
        dirs[:] = [entry for entry in dirs if entry not in skip_dirs]
        if "packages.lock.json" in files:
            lockfiles.append(Path(current) / "packages.lock.json")

if not lockfiles:
    print("FAIL: no packages.lock.json files found; closure cannot be proven", file=sys.stderr)
    sys.exit(1)

entries = 0
mismatches: list[str] = []
parse_errors: list[str] = []
for path in sorted(set(lockfiles)):
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except Exception as exc:
        parse_errors.append(f"{path}: {exc}")
        continue
    dependencies = data.get("dependencies")
    if not isinstance(dependencies, dict):
        parse_errors.append(f"{path}: missing dependencies object")
        continue
    for target, packages in dependencies.items():
        if not isinstance(packages, dict):
            continue
        for package_id, metadata in packages.items():
            if not package_id.startswith("PubSoft."):
                continue
            entries += 1
            resolved = metadata.get("resolved") if isinstance(metadata, dict) else None
            if resolved != expected:
                mismatches.append(f"{path}: {target}: {package_id} resolved={resolved!r}, expected={expected}")

if parse_errors:
    print("FAIL: lockfile parse errors:", file=sys.stderr)
    for error in parse_errors:
        print(f"  - {error}", file=sys.stderr)
    sys.exit(1)
if entries == 0:
    print("FAIL: no PubSoft.* entries found; scan root does not prove a PubSoft consumer closure", file=sys.stderr)
    sys.exit(1)
if mismatches:
    print(f"FAIL: mixed or non-target PubSoft closure for expected wave {expected}:", file=sys.stderr)
    for mismatch in mismatches:
        print(f"  - {mismatch}", file=sys.stderr)
    sys.exit(1)

print(f"OK: {entries} PubSoft.* lockfile entries across {len(set(lockfiles))} files resolve exactly {expected}")
PY
