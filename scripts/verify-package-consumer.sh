#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
consumer_project="$repo_root/tests/PubSoft.PackageConsumerSmoke/PubSoft.PackageConsumerSmoke.csproj"
# Shipped set == smoke set is enforced by AssertConsumerParity in
# tests/Directory.Build.targets, so the loop can glob the smoke projects directly.
mapfile -t consumer_projects < <(find "$repo_root/tests" -mindepth 2 -maxdepth 2 \
  -name "*ConsumerSmoke.csproj" ! -name "PubSoft.PackageConsumerSmoke.csproj" | sort)
feed="$(mktemp -d)"
packages="$(mktemp -d)"
nuget_config="$(mktemp)"
trap 'rm -rf "$feed" "$packages" "$nuget_config"' EXIT

dotnet restore "$repo_root/PubSoft.sln"
dotnet pack "$repo_root/PubSoft.sln" -c Release -o "$feed" --no-restore
cat > "$nuget_config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="PubSoft.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF

NUGET_PACKAGES="$packages" dotnet restore "$consumer_project" --configfile "$nuget_config"
NUGET_PACKAGES="$packages" dotnet run --project "$consumer_project" -c Release --no-restore
for project in "${consumer_projects[@]}"; do
  NUGET_PACKAGES="$packages" dotnet restore "$project" --configfile "$nuget_config"
  NUGET_PACKAGES="$packages" dotnet run --project "$project" -c Release --no-restore
done

# The Docs package ships offline Node generators. The MSBuild smoke target already
# asserts the buildTransitive paths exist; when Node is available in the verification
# environment, also prove the packaged handoff entry point is syntactically valid and
# executable. The richer behavioral fixture gate lives in scripts/verify-apihandoff.sh.
if command -v node >/dev/null 2>&1; then
  shopt -s nullglob
  handoff_scripts=("$packages"/pubsoft.aspnetcore.docs/*/tools/apihandoff.mjs)
  if [ "${#handoff_scripts[@]}" -eq 0 ]; then
    echo "FAIL: packaged apihandoff.mjs not found in isolated NuGet cache" >&2
    exit 1
  fi
  node --check "${handoff_scripts[0]}"
  node "${handoff_scripts[0]}" --help >/dev/null
fi
