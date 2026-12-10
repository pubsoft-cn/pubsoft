#!/usr/bin/env bash
# Run a command with ephemeral integration-test dependencies up, then remove them.
# Usage: bash scripts/with-test-dependencies.sh dotnet test ...
# Set PUBSOFT_TEST_DEPENDENCIES_EXTERNAL=1 to use externally managed dependencies.
# Set PUBSOFT_TEST_DEPENDENCIES_KEEP_UP=1 to leave the composition running for iteration.
set -euo pipefail
cd "$(dirname "$0")/.."

if [ "$#" -eq 0 ]; then
  echo "usage: bash scripts/with-test-dependencies.sh <command> [args...]" >&2
  exit 2
fi

# Mirror CI defaults so integration coverage is real rather than accidentally skipped.
# MySQL TLS/pooling are disabled only for the ephemeral loopback container to bypass
# upstream MySql.Data concurrent SSL-startup/pool-management races; external overrides
# keep their own TLS and pooling posture. Public-key retrieval is enabled only because
# fresh MySQL 8.4 caching_sha2_password cannot complete a non-TLS loopback login without it.
export PUBSOFT_REDIS="${PUBSOFT_REDIS:-localhost:7000,abortConnect=false}"
export PUBSOFT_MYSQL="${PUBSOFT_MYSQL:-Server=localhost;Port=3307;Database=pubsoft_test;User=root;Password=pubsoft-it;AllowUserVariables=True;SslMode=Disabled;Pooling=False;AllowPublicKeyRetrieval=True}"
export PUBSOFT_AMQP="${PUBSOFT_AMQP:-amqp://guest:guest@localhost:5673}"
export PUBSOFT_MQTT="${PUBSOFT_MQTT:-mqtt://localhost:1883}"

started=0
if [ "${PUBSOFT_TEST_DEPENDENCIES_EXTERNAL:-0}" != "1" ]; then
  bash scripts/test-dependencies-up.sh
  started=1
fi

cleanup() {
  if [ "$started" = "1" ] && [ "${PUBSOFT_TEST_DEPENDENCIES_KEEP_UP:-0}" != "1" ]; then
    if ! bash scripts/test-dependencies-down.sh; then
      echo "warning: failed to remove test dependency composition" >&2
    fi
  fi
}
trap cleanup EXIT

"$@"
