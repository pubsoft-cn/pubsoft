#!/usr/bin/env bash
# Generates one CycloneDX SBOM per shipped package into sbom/ — library-granularity
# documents matching how downstream consumers perform component due diligence
# (EU CRA Annex I Part II: machine-readable component documentation).
# The CycloneDX tool version is pinned and enforced here so CI and local runs
# can never diverge on tool version. Projects must be restored first — the
# generator reads obj/project.assets.json and never performs its own restore.
#
# Usage: generate-sbom.sh <version> [single-project.csproj]
#   With a project path, only that package is generated (local smoke mirror);
#   otherwise every src project is generated and the count must equal the
#   number of nupkgs in feed/ when that directory exists.
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:?usage: generate-sbom.sh <version> [single-project.csproj]}"
SINGLE="${2:-}"
TOOL_VERSION="6.3.2"

# Pinned tool bootstrap: install when absent, correct the version when stale.
if ! dotnet tool install --global CycloneDX --version "$TOOL_VERSION" >/dev/null 2>&1; then
    dotnet tool update --global CycloneDX --version "$TOOL_VERSION" >/dev/null
fi

mkdir -p sbom
count=0
generate() {
    local csproj="$1" name
    name="$(basename "$csproj" .csproj)"
    dotnet-CycloneDX "$csproj" --json --disable-package-restore \
        --set-name "$name" --set-version "$VERSION" --set-type library \
        --output sbom --filename "$name.sbom.json" >/dev/null
    count=$((count + 1))
}

if [ -n "$SINGLE" ]; then
    generate "$SINGLE"
    echo "generated sbom/$(basename "$SINGLE" .csproj).sbom.json"
    exit 0
fi

rm -f sbom/*.sbom.json
while IFS= read -r csproj; do
    generate "$csproj"
done < <(find src -name '*.csproj' | sort)

echo "generated $count SBOMs"
if [ -d feed ] && compgen -G 'feed/*.nupkg' >/dev/null; then
    nupkg_count="$(find feed -maxdepth 1 -name '*.nupkg' | wc -l)"
    if [ "$count" -ne "$nupkg_count" ]; then
        echo "FAIL: SBOM count ($count) != nupkg count ($nupkg_count) — a shipped package is missing its SBOM" >&2
        exit 1
    fi
    echo "SBOM count matches nupkg count ($count)"
fi
