#!/usr/bin/env bash
# Remove the ephemeral integration-test dependency composition and its anonymous volumes.
set -euo pipefail
cd "$(dirname "$0")/.."

if ! docker compose version >/dev/null 2>&1; then
  exit 0
fi

docker compose -f docker-compose.test.yml down -v --remove-orphans
