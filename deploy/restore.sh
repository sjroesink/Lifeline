#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
: "${COMPOSE_PROJECT_NAME:?Use a new Compose project name for the restore}"
: "${LIFE_PORT:?Choose an available loopback port}"
snapshot=${1:?Provide a snapshot ID}
case "$COMPOSE_PROJECT_NAME" in *[!a-z0-9_-]*|'') exit 2;; esac
if [ -n "$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")" ] || [ -n "$(docker compose ps -aq)" ]; then
  echo 'Restore requires empty volumes and a new Compose project.' >&2; exit 1
fi
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar" "$staging/latest-keys.tar"; rmdir "$staging"' EXIT
restic dump "$snapshot" /database.dump > "$staging/database.dump"
restic dump "$snapshot" /keys.tar > "$staging/keys.tar"
restic dump --tag daglicht latest /keys.tar > "$staging/latest-keys.tar"
docker compose up -d --wait db
docker compose exec -T db pg_restore -U life -d life --no-owner --exit-on-error --single-transaction < "$staging/database.dump"
docker compose run --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - < "$staging/keys.tar"
# Apply later erasures before the restored application becomes accessible.
docker compose run --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - ./privacy < "$staging/latest-keys.tar"
docker compose exec -T db psql -v ON_ERROR_STOP=1 -U life -d life -c 'UPDATE sources SET paused=true'
docker compose up -d app
echo 'Sources are paused. Verify row counts, erasures and a known night before reconnecting them.'
