# Source this file before `dotnet pack` when package bytes may be pushed or compared.
# It pins archive timestamps to the current commit time (or a fixed zip-era fallback)
# and normalizes compiler-emitted source paths, making same-input packages
# bit-reproducible across machines on .NET 10. Callers may override
# DeterministicTimestamp/SOURCE_DATE_EPOCH for reproduction experiments.
if [ -z "${DeterministicTimestamp+x}" ]; then
  if [ -n "${SOURCE_DATE_EPOCH:-}" ]; then
    DeterministicTimestamp="$SOURCE_DATE_EPOCH"
  else
    DeterministicTimestamp="$(git log -1 --pretty=%ct HEAD 2>/dev/null || true)"
    if [ -z "$DeterministicTimestamp" ]; then
      # 1980-01-01T00:00:00Z - the zip epoch; valid even outside a git checkout.
      DeterministicTimestamp=315532800
    fi
  fi
fi
SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-$DeterministicTimestamp}"
ContinuousIntegrationBuild="${ContinuousIntegrationBuild:-true}"
export DeterministicTimestamp SOURCE_DATE_EPOCH ContinuousIntegrationBuild
