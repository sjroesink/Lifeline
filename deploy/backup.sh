#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar" "$staging/app-image.id" "$staging/app-image.tar" "$staging/backup-time" "$staging/compose.yaml" "$staging/owner.env"; rmdir "$staging"' EXIT
set -- database.dump keys.tar app-image.id app-image.tar backup-time
if [ -n "${LIFE_BACKUP_COMPOSE_FILE:-}" ] || [ -n "${LIFE_BACKUP_ENV_FILE:-}" ]; then
  cp "${LIFE_BACKUP_COMPOSE_FILE:?Set the Compose file to back up}" "$staging/compose.yaml"
  cp "${LIFE_BACKUP_ENV_FILE:?Set the associated environment file}" "$staging/owner.env"
  set -- "$@" compose.yaml owner.env
fi
app=$(docker compose ps -q app)
db=$(docker compose ps -q db)
: "${app:?Start the application before creating a backup}"
: "${db:?Start PostgreSQL before creating a backup}"
image=$(docker container inspect --format '{{.Image}}' "$app")
printf '%s\n' "$image" > "$staging/app-image.id"
docker image save --output "$staging/app-image.tar" "$image"
date -u '+%Y-%m-%dT%H:%M:%SZ' > "$staging/backup-time"
docker exec "$db" pg_dump -U life -d life -Fc --exclude-table-data=public.mobile_devices \
  --exclude-table-data=public.mobile_pairing > "$staging/database.dump"
docker exec "$app" tar -C /state/keys -cf - . > "$staging/keys.tar"
if [ "$app" != "$(docker compose ps -q app)" ] || [ "$db" != "$(docker compose ps -q db)" ]; then
  echo 'The installation changed during backup. Run the backup again after deployment.' >&2
  exit 1
fi
(cd "$staging" && restic backup --tag daglicht "$@")
has_status=$(docker exec "$db" psql -XAt -v ON_ERROR_STOP=1 -U life -d life -c "SELECT to_regclass('public.maintenance_status') IS NOT NULL")
if [ "$has_status" = t ]; then
  # A snapshot exists even when a subsequent retention operation fails.
  docker exec -i "$db" psql -Xq -v ON_ERROR_STOP=1 -U life -d life -v captured="$(cat "$staging/backup-time")" <<'SQL'
UPDATE maintenance_status SET last_backup_at=greatest(last_backup_at, :'captured'::timestamptz) WHERE singleton;
SQL
fi
restic forget --tag daglicht --group-by host,tags --keep-daily 14 --keep-weekly 8 --keep-monthly 12
