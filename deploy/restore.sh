#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
: "${COMPOSE_PROJECT_NAME:?Use a new Compose project name for the restore}"
: "${LIFE_PORT:?Choose an available loopback port}"
snapshot=${1:?Provide a snapshot ID}
case "$COMPOSE_PROJECT_NAME" in *[!a-z0-9_-]*|'') exit 2;; esac
source_project=${LIFE_DRILL_SOURCE_PROJECT:-}
source_docker() {
  if [ -n "${LIFE_DRILL_SOURCE_CONTEXT:-}" ]; then
    docker --context "$LIFE_DRILL_SOURCE_CONTEXT" "$@"
  else
    docker "$@"
  fi
}
if [ -n "$source_project" ]; then
  case "$source_project" in *[!a-z0-9_-]*) echo 'Invalid source project name.' >&2; exit 2;; esac
  [ "$source_project" != "$COMPOSE_PROJECT_NAME" ] || { echo 'Choose a separate recovery project.' >&2; exit 2; }
  source_db=$(source_docker ps -q --filter "label=com.docker.compose.project=$source_project" --filter "label=com.docker.compose.service=db")
  : "${source_db:?Start the source project before recording a recovery drill}"
  # Production overrides can bind live host directories. The drill uses fresh project volumes.
  export COMPOSE_FILE="$PWD/compose.yaml"
  LIFELINE_POSTGRES_IMAGE=$(source_docker container inspect --format '{{.Config.Image}}' "$source_db")
  export LIFELINE_POSTGRES_IMAGE
  for volume in "${COMPOSE_PROJECT_NAME}_database" "${COMPOSE_PROJECT_NAME}_keys"; do
    if docker volume inspect "$volume" >/dev/null 2>&1; then
      echo 'The recovery project requires unused database and key volumes.' >&2; exit 1
    fi
  done
fi
volumes=$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")
containers=$(docker compose ps -aq)
if [ -n "$volumes" ] || [ -n "$containers" ]; then
  echo 'Restore requires empty volumes and a new Compose project.' >&2; exit 1
fi
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar" "$staging/latest-keys.tar" "$staging/app-image.id" "$staging/app-image.tar" "$staging/backup-time"; rmdir "$staging"' EXIT
restic restore "$snapshot" --target "$staging" --include /database.dump --include /keys.tar --include /app-image.id --include /app-image.tar --include /backup-time
if [ ! -s "$staging/database.dump" ] || [ ! -s "$staging/keys.tar" ]; then
  echo 'The snapshot is missing its database dump or key archive.' >&2
  exit 1
fi
restic dump --tag daglicht latest /keys.tar > "$staging/latest-keys.tar"
if [ -n "$source_project" ] && { [ ! -s "$staging/backup-time" ] || [ ! -s "$staging/app-image.id" ]; }; then
  echo 'Recording a drill requires a snapshot with its capture time and application image.' >&2; exit 1
fi
pull_policy=missing
image=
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
else
  echo 'Legacy snapshot without an application image. Using the application configured in Compose.' >&2
fi
supports_erasure_markers() {
  if [ "$google_erasure" = yes ] &&
    [ "$(docker image inspect --format '{{ index .Config.Labels "io.lifeline.erasure-format" }}' "$1" 2>/dev/null)" != google-record-v1 ]; then
    return 1
  fi
  if [ "$manual_trip_erasure" = yes ] &&
    [ "$(docker image inspect --format '{{ index .Config.Labels "io.lifeline.manual-trip-erasure" }}' "$1" 2>/dev/null)" != v1 ]; then
    return 1
  fi
}
key_entries=$(tar -tf "$staging/keys.tar" && tar -tf "$staging/latest-keys.tar")
google_erasure=no
manual_trip_erasure=no
if printf '%s\n' "$key_entries" | grep -Eq '/[0-9A-F]{64}-google-record\.json$'; then google_erasure=yes; fi
if printf '%s\n' "$key_entries" | grep -Eq '/[0-9a-f]{32}-manual-trip\.json$'; then manual_trip_erasure=yes; fi
if [ "$google_erasure" = yes ] || [ "$manual_trip_erasure" = yes ]; then
  configured_image=$(docker compose config app | awk '
    /^  app:$/ { app=1; next }
    /^  [^ ]/ { app=0 }
    app && /^    image: / { print $2; exit }')
  if ! supports_erasure_markers "${image:-$configured_image}"; then
    recovery_image=${LIFE_RESTORE_APP_IMAGE:-$configured_image}
    : "${recovery_image:?Choose a compatible Lifeline image with LIFE_RESTORE_APP_IMAGE}"
    if ! docker image inspect "$recovery_image" >/dev/null 2>&1; then
      docker pull "$recovery_image"
    fi
    if ! supports_erasure_markers "$recovery_image"; then
      echo 'Restore requires a Lifeline image that can replay the stored location erasures. Pull the current release or set LIFE_RESTORE_APP_IMAGE.' >&2
      exit 1
    fi
    image=$(docker image inspect --format '{{.Id}}' "$recovery_image")
    echo 'Using a newer application to replay location erasures before serving data.'
  fi
fi
if [ -n "$image" ]; then
  LIFELINE_IMAGE="lifeline-recovery:${image#sha256:}"
  docker image tag "$image" "$LIFELINE_IMAGE"
  export LIFELINE_IMAGE
  pull_policy=never
  printf 'Keep LIFELINE_IMAGE=%s in the recovery project configuration.\n' "$LIFELINE_IMAGE"
fi
docker compose up -d --wait db
docker compose exec -T db pg_restore -U life -d life --no-owner --exit-on-error --single-transaction < "$staging/database.dump"
docker compose run --pull "$pull_policy" --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - < "$staging/keys.tar"
# Apply later erasures before the restored application becomes accessible.
docker compose run --pull "$pull_policy" --rm --no-deps -T --entrypoint tar app -C /state/keys -xf - ./privacy < "$staging/latest-keys.tar"
docker compose exec -T db psql -v ON_ERROR_STOP=1 -U life -d life -c 'UPDATE sources SET paused=true'
# Operational timestamps belong to the running installation that recorded them.
has_status=$(docker compose exec -T db psql -XAt -v ON_ERROR_STOP=1 -U life -d life -c "SELECT to_regclass('public.maintenance_status') IS NOT NULL")
if [ "$has_status" = t ]; then
  docker compose exec -T db psql -Xq -v ON_ERROR_STOP=1 -U life -d life -c 'UPDATE maintenance_status SET last_backup_at=NULL,last_verified_restore_at=NULL,verified_snapshot_at=NULL'
fi
docker compose up -d --no-deps --no-build --pull never app
if [ -n "$source_project" ]; then
  restored_app=$(docker compose ps -q app)
  [ "$(docker container inspect --format '{{.Image}}' "$restored_app")" = "$image" ] ||
    { echo 'The recovery application image differs from the verified image.' >&2; exit 1; }
  curl --retry 20 --retry-all-errors --retry-delay 2 -fsS "http://127.0.0.1:$LIFE_PORT/health/ready" > /dev/null
  restored_id=$(docker compose exec -T db psql -XAt -v ON_ERROR_STOP=1 -U life -d life -c \
    "SELECT installation_id FROM maintenance_status WHERE singleton AND NOT EXISTS(SELECT FROM sources WHERE NOT paused)
     AND NOT EXISTS(SELECT FROM mobile_devices) AND NOT EXISTS(SELECT FROM mobile_pairing)")
  : "${restored_id:?The recovered installation did not pass the integration and device checks}"
  recorded=$(source_docker exec -i "$source_db" psql -XAtq -v ON_ERROR_STOP=1 -U life -d life \
    -v restored_id="$restored_id" -v captured="$(cat "$staging/backup-time")" <<'SQL'
UPDATE maintenance_status SET last_verified_restore_at=now(),verified_snapshot_at=:'captured'::timestamptz
WHERE singleton AND installation_id=:'restored_id'::uuid AND last_backup_at>=:'captured'::timestamptz
RETURNING 'verified';
SQL
  )
  [ "$recorded" = verified ] || { echo 'The source installation did not match the recovered backup.' >&2; exit 1; }
  echo 'Recorded the successful recovery drill in the source installation.'
fi
echo 'Sources are paused. Verify row counts, erasures and a known night before reconnecting them.'
