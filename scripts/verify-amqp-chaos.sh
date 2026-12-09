#!/bin/bash
# Isolated RabbitMQ chaos gate. Starts a dedicated broker, lets the test kill and
# restart that container, then removes only the container created by this script.
# Intentionally separate from verify-before-push: it mutates Docker container state
# and is slower/flakier than the normal deterministic integration gate.
set -euo pipefail
cd "$(dirname "$0")/.."

container="${PUBSOFT_AMQP_CHAOS_CONTAINER:-pubsoft-test-amqp-chaos}"
port="${PUBSOFT_AMQP_CHAOS_PORT:-5674}"
image="${PUBSOFT_AMQP_CHAOS_IMAGE:-rabbitmq:4}"

if ! command -v docker >/dev/null 2>&1; then
  echo "docker is required for the AMQP chaos harness"
  exit 1
fi
if docker inspect "$container" >/dev/null 2>&1; then
  echo "refusing to reuse existing container '$container'; remove it or set PUBSOFT_AMQP_CHAOS_CONTAINER"
  exit 1
fi

created=0
cleanup() {
  if [ "$created" = 1 ]; then
    docker rm -f "$container" >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

docker run -d --name "$container" --user rabbitmq -p "$port:5672" "$image" >/dev/null
created=1
for i in $(seq 1 60); do
  if docker exec "$container" rabbitmqctl ping --quiet >/dev/null 2>&1 \
    && timeout 2 bash -c "echo > /dev/tcp/localhost/$port" 2>/dev/null; then
    echo "rabbitmq chaos broker ready after $((i * 2))s"
    break
  fi
  if [ "$i" = 60 ]; then
    docker logs "$container" 2>&1 | tail -30
    echo "rabbitmq chaos broker failed to become ready"
    exit 1
  fi
  sleep 2
done

PUBSOFT_AMQP_CHAOS="amqp://guest:guest@localhost:$port" \
PUBSOFT_AMQP_CHAOS_CONTAINER="$container" \
dotnet test tests/PubSoft.Data.Tests/PubSoft.Data.Tests.csproj -c Release --no-restore \
  --filter 'FullyQualifiedName~AmqpChaosTests'
