#!/bin/bash
# Isolated RabbitMQ chaos gate. Starts a dedicated broker behind Toxiproxy, lets
# tests kill/restart the broker, reset/partition/delay proxied TCP traffic, and
# blackhole publisher confirms, then removes only the containers/network created
# by this script. Intentionally separate from verify-before-push: it mutates Docker
# container state and is slower than the normal deterministic integration gate.
set -euo pipefail
cd "$(dirname "$0")/.."

container="${PUBSOFT_AMQP_CHAOS_CONTAINER:-pubsoft-test-amqp-chaos}"
proxy_container="$container-toxiproxy"
network="$container-net"
# 0 lets Docker allocate ephemeral loopback ports, avoiding collisions between
# concurrent local runs and pre-existing services; set the variables to pin ports.
port="${PUBSOFT_AMQP_CHAOS_PORT:-0}"
api_port="${PUBSOFT_AMQP_TOXIPROXY_API_PORT:-0}"
# Default images are rabbitmq:4.4.1 and toxiproxy:2.12.0 pinned by digest so the
# mutating harness stays reproducible; either can be overridden explicitly for
# compatibility or upgrade testing.
image="${PUBSOFT_AMQP_CHAOS_IMAGE:-rabbitmq@sha256:081a2fa04e33290157429b45fd6ec58ac4ed4007d7851fdc33d9d18f626699d7}"
toxiproxy_image="${PUBSOFT_AMQP_TOXIPROXY_IMAGE:-ghcr.io/shopify/toxiproxy@sha256:9378ed52a28bc50edc1350f936f518f31fa95f0d15917d6eb40b8e376d1a214e}"

for cmd in docker curl; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "$cmd is required for the AMQP chaos harness"
    exit 1
  fi
done
for existing in "$container" "$proxy_container"; do
  if docker inspect "$existing" >/dev/null 2>&1; then
    echo "refusing to reuse existing container '$existing'; remove it or set PUBSOFT_AMQP_CHAOS_CONTAINER"
    exit 1
  fi
done
if docker network inspect "$network" >/dev/null 2>&1; then
  echo "refusing to reuse existing network '$network'; remove it first"
  exit 1
fi

created=0
cleanup() {
  if [ "$created" = 1 ]; then
    docker rm -f "$proxy_container" "$container" >/dev/null 2>&1 || true
    docker network rm "$network" >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

docker network create "$network" >/dev/null
created=1
docker run -d --name "$container" --user rabbitmq --network "$network" --network-alias rabbitmq "$image" >/dev/null
docker run -d --name "$proxy_container" --network "$network" -p "127.0.0.1:$port:5674" -p "127.0.0.1:$api_port:8474" "$toxiproxy_image" >/dev/null
port_mapping="$(docker port "$proxy_container" 5674/tcp | head -n 1)"
api_port_mapping="$(docker port "$proxy_container" 8474/tcp | head -n 1)"
port="${port_mapping##*:}"
api_port="${api_port_mapping##*:}"
for resolved_port in "$port" "$api_port"; do
  case "$resolved_port" in
    ''|*[!0-9]*)
      echo "failed to resolve toxiproxy loopback ports"
      exit 1
      ;;
  esac
done

for i in $(seq 1 60); do
  if docker exec "$container" rabbitmqctl ping --quiet >/dev/null 2>&1; then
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
for i in $(seq 1 30); do
  if curl -fsS "http://localhost:$api_port/version" >/dev/null 2>&1; then
    break
  fi
  if [ "$i" = 30 ]; then
    docker logs "$proxy_container" 2>&1 | tail -30
    echo "toxiproxy failed to become ready"
    exit 1
  fi
  sleep 1
done
curl -fsS -X POST -H 'Content-Type: application/json' \
  -d '{"name":"amqp","listen":":5674","upstream":"rabbitmq:5672","enabled":true}' \
  "http://localhost:$api_port/proxies" >/dev/null

echo "rabbitmq chaos proxy ready: amqp=127.0.0.1:$port api=127.0.0.1:$api_port"

PUBSOFT_AMQP_CHAOS="amqp://guest:guest@localhost:$port" \
PUBSOFT_AMQP_CHAOS_CONTAINER="$container" \
PUBSOFT_AMQP_TOXIPROXY="http://localhost:$api_port" \
PUBSOFT_AMQP_TOXIPROXY_NAME="amqp" \
dotnet test tests/PubSoft.Data.Tests/PubSoft.Data.Tests.csproj -c Release \
  --filter 'FullyQualifiedName~AmqpChaosTests'
