#!/usr/bin/env bash
# Run from a Linux Docker host with a local filesystem for disposable PostgreSQL data.
set -euo pipefail
umask 077
root=$(cd "$(dirname "$0")/.." && pwd)
checks=$(realpath "${1:?Supply the directory containing the Release build of Checks.dll}")
storage=$(realpath "${2:?Supply a temporary storage directory on the target disk}")
[[ -r "$checks/Checks.dll" && -r "$checks/Life.runtimeconfig.json" && -d "$storage" ]]
for tool in docker restic nsenter curl jq openssl; do command -v "$tool" >/dev/null; done
available=$(df -Pk "$storage" | awk 'END {print $4}')
if (( available < 16 * 1024 * 1024 )); then
  echo 'The five-year backup and recovery drill needs at least 16 GiB free.' >&2
  exit 1
fi

run=$(mktemp -d "$storage/lifeline-benchmark.XXXXXXXX")
project="lifeline-bench-$(openssl rand -hex 8)"
export COMPOSE_PROJECT_NAME=$project
export COMPOSE_FILE="$run/compose.yaml:$run/benchmark.yaml"
export TMPDIR="$run/tmp" RESTIC_CACHE_DIR="$run/restic-cache"
export RESTIC_PASSWORD_FILE="$run/backup-password" RESTIC_REPOSITORY="$run/repository"
export LIFELINE_IMAGE=${LIFELINE_IMAGE:-ghcr.io/sjroesink/lifeline:latest}
export BENCHMARK_POSTGRES_IMAGE=${BENCHMARK_POSTGRES_IMAGE:-postgres:18.7-bookworm}
export BENCHMARK_DATABASE_DIR="$run/original-db"
export BENCHMARK_INITIAL_DB=postgres
cleanup() {
  local result=$?
  for installation in "$project-recovery" "$project"; do
    COMPOSE_PROJECT_NAME=$installation docker compose down --volumes || return 1
  done
  if [[ "$(dirname "$run")" == "$storage" && "$(basename "$run")" == lifeline-benchmark.???????? ]]; then
    rm -rf -- "$run"
  fi
  return "$result"
}
mkdir "$TMPDIR" "$run/original-db" "$run/recovered-db"
cp "$root/compose.yaml" "$run/compose.yaml"
cp -r "$root/deploy" "$run/deploy"
cd "$run"
sh deploy/init.sh >/dev/null
cat > benchmark.yaml <<'YAML'
services:
  db:
    image: ${BENCHMARK_POSTGRES_IMAGE}
    environment:
      POSTGRES_DB: ${BENCHMARK_INITIAL_DB}
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U life -d postgres"]
  app:
    ports: !reset []
networks:
  default:
    internal: true
volumes:
  database:
    driver: local
    driver_opts:
      type: none
      o: bind
      device: ${BENCHMARK_DATABASE_DIR}
YAML
source .env
export LIFE_PORT=0 LOCAL_HTTP=true
trap cleanup EXIT
openssl rand -hex 32 > "$RESTIC_PASSWORD_FILE"
restic init >/dev/null
docker compose up -d --wait db
db=$(docker compose ps -q db)
# The suite reaches only its own PostgreSQL and loopback HTTP fixtures.
export LIFE_TEST_DB="Host=127.0.0.1;Database=postgres;Username=life;Password=$POSTGRES_PASSWORD"
docker run --rm --network "container:$db" --workdir /tmp --entrypoint dotnet \
  --volume "$checks:/checks:ro" --env LIFE_TEST_DB --env LIFE_BENCHMARK=1 \
  "$LIFELINE_IMAGE" /checks/Checks.dll --prepare-benchmark-recovery
unset LIFE_TEST_DB
sql() { docker compose exec -T db psql -XAt -v ON_ERROR_STOP=1 -U life -d life -c "$1"; }
sql 'UPDATE sources SET paused=true' >/dev/null
docker compose up -d --no-build --pull never app
request() { nsenter --target "$app_pid" --net curl -fsS --max-time 30 "$@"; }
ready() {
  app_pid=$(docker inspect --format '{{.State.Pid}}' "$(docker compose ps -q app)")
  request --retry 30 --retry-connrefused --retry-delay 1 http://127.0.0.1:8080/health/ready >/dev/null
}
ready
summary() {
  sql "SELECT count(*),sum(value::numeric) FROM points WHERE dataset='history' AND metric='environment'"
}
before=$(summary)
[[ ${before%%|*} -gt 10000000 ]]
jq -n --arg password "$OWNER_PASSWORD" '{password:$password}' |
  request -o /dev/null -c "$run/session" -H 'Content-Type: application/json' -H 'X-Life-Request: 1' \
    -d @- http://127.0.0.1:8080/api/v1/login
report() {
  request -b "$run/session" "http://127.0.0.1:8080/api/v1/trends?end=$report_end&days=365" |
    jq -ceS 'select(length == 365 and any(.[]; .seconds != null and .hrv != null))' | sha256sum
}
report_end=$(sql "SELECT max(day)-1 FROM points WHERE metric='environment'")
original_report=$(report)
echo "Database size before backup: $(sql 'SELECT pg_database_size(current_database())') bytes."
start=$SECONDS
sh deploy/backup.sh
echo "Encrypted backup: $((SECONDS-start)) seconds, $(du -sb "$RESTIC_REPOSITORY" | cut -f1) repository bytes."
snapshot=$(restic snapshots --json --tag daglicht | jq -er 'if length == 1 then .[0].id else error("Expected one snapshot") end')
restic check --read-data

# Recover with the original installation offline. This also releases its Docker subnet.
docker compose down
export COMPOSE_PROJECT_NAME="$project-recovery" BENCHMARK_DATABASE_DIR="$run/recovered-db"
# restore.sh expects the standard empty life database on freshly initialized storage.
export BENCHMARK_INITIAL_DB=life
start=$SECONDS
sh deploy/restore.sh "$snapshot"
ready
recovered_report=$(report)
[[ "$(summary)" == "$before" && "$recovered_report" == "$original_report" ]]
[[ "$(sql 'SELECT count(*) FROM sources WHERE NOT paused')" == 0 ]]
echo "Recovery including checks: $((SECONDS-start)) seconds. Sensor count, value sum, original session and 365-day API report verified."
