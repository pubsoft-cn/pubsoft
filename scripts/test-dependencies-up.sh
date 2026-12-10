#!/usr/bin/env bash
# Start the ephemeral integration-test dependency composition and wait until it is usable.
set -euo pipefail
cd "$(dirname "$0")/.."

if ! docker compose version >/dev/null 2>&1; then
  echo "docker compose v2 is required for test dependencies" >&2
  exit 1
fi

if ! docker compose -f docker-compose.test.yml up -d --wait; then
  docker compose -f docker-compose.test.yml ps || true
  docker compose -f docker-compose.test.yml logs --tail=80 || true
  exit 1
fi

wait_for_tcp() {
  local name="$1" port="$2"
  for attempt in $(seq 1 60); do
    if timeout 2 bash -c "echo > /dev/tcp/127.0.0.1/$port" 2>/dev/null; then
      return 0
    fi
    sleep 1
  done
  echo "$name did not listen on loopback port $port in time" >&2
  return 1
}

wait_for_tcp redis-cluster 7000
wait_for_tcp mysql 3307
wait_for_tcp rabbitmq 5673
wait_for_tcp mosquitto 1883

echo "test dependencies ready (redis=7000 mysql=3307 rabbitmq=5673 mosquitto=1883)"
