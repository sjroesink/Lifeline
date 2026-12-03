#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar" "$staging/app-image.id" "$staging/app-image.tar"; rmdir "$staging"' EXIT
app=$(docker compose ps -q app)
db=$(docker compose ps -q db)
: "${app:?Start the application before creating a backup}"
: "${db:?Start PostgreSQL before creating a backup}"
image=$(docker container inspect --format '{{.Image}}' "$app")
printf '%s\n' "$image" > "$staging/app-image.id"
docker image save --output "$staging/app-image.tar" "$image"
docker exec "$db" pg_dump -U life -d life -Fc --exclude-table-data=public.mobile_devices \
  --exclude-table-data=public.mobile_pairing > "$staging/database.dump"
docker exec "$app" tar -C /state/keys -cf - . > "$staging/keys.tar"
if [ "$app" != "$(docker compose ps -q app)" ] || [ "$db" != "$(docker compose ps -q db)" ]; then
  echo 'The installation changed during backup. Run the backup again after deployment.' >&2
  exit 1
fi
(cd "$staging" && restic backup --tag daglicht database.dump keys.tar app-image.id app-image.tar)
restic forget --tag daglicht --group-by host,tags --keep-daily 14 --keep-weekly 8 --keep-monthly 12
