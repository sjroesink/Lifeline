#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
: "${COMPOSE_PROJECT_NAME:?Use a new Compose project name for the restore}"
: "${LIFE_PORT:?Choose an available loopback port}"
snapshot=${1:?Provide a snapshot ID}
case "$COMPOSE_PROJECT_NAME" in *[!a-z0-9_-]*|'') exit 2;; esac
volumes=$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")
containers=$(docker compose ps -aq)
if [ -n "$volumes" ] || [ -n "$containers" ]; then
  echo 'Restore requires empty volumes and a new Compose project.' >&2; exit 1
fi
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar" "$staging/latest-keys.tar" "$staging/app-image.id" "$staging/app-image.tar"; rmdir "$staging"' EXIT
restic restore "$snapshot" --target "$staging" --include /database.dump --include /keys.tar --include /app-image.id --include /app-image.tar
if [ ! -s "$staging/database.dump" ] || [ ! -s "$staging/keys.tar" ]; then
  echo 'The snapshot is missing its database dump or key archive.' >&2
  exit 1
fi
restic dump --tag daglicht latest /keys.tar > "$staging/latest-keys.tar"
pull_policy=missing
if [ -e "$staging/app-image.id" ] || [ -e "$staging/app-image.tar" ]; then
  image=$(cat "$staging/app-image.id")
  digest=${image#sha256:}
  case "$digest" in *[!0-9a-f]*|'') echo 'Invalid application image ID in snapshot.' >&2; exit 1;; esac
  if [ "$image" != "sha256:$digest" ] || [ "${#digest}" -ne 64 ] || [ ! -s "$staging/app-image.tar" ]; then
    echo 'Incomplete application image in snapshot.' >&2
    exit 1
  fi
  docker image load --input "$staging/app-image.tar"
  installed=$(docker image inspect --format '{{.Id}}' "$image")
  [ "$installed" = "$image" ] || { echo 'Application image ID mismatch.' >&2; exit 1; }
  LIFELINE_IMAGE="lifeline-recovery:$digest"
  docker image tag "$image" "$LIFELINE_IMAGE"
  export LIFELINE_IMAGE
  pull_policy=never
  printf 'Restoring the archived application. Keep LIFELINE_IMAGE=%s in the recovery project configuration.\n' "$LIFELINE_IMAGE"
else
  echo 'Legacy snapshot without an application image. Using the application configured in Compose.' >&2
fi
docker compose up -d --wait db
docker compose exec -T db pg_restore -U life -d life --no-owner --exit-on-error --single-transaction < "$staging/database.dump"
docker compose run --pull "$pull_policy" --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - < "$staging/keys.tar"
# Apply later erasures before the restored application becomes accessible.
docker compose run --pull "$pull_policy" --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - ./privacy < "$staging/latest-keys.tar"
docker compose exec -T db psql -v ON_ERROR_STOP=1 -U life -d life -c 'UPDATE sources SET paused=true'
docker compose up -d --no-deps --no-build --pull never app
echo 'Sources are paused. Verify row counts, erasures and a known night before reconnecting them.'
