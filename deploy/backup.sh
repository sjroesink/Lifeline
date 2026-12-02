#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
: "${RESTIC_REPOSITORY:?Set RESTIC_REPOSITORY}"
: "${RESTIC_PASSWORD_FILE:?Set RESTIC_PASSWORD_FILE}"
umask 077
staging=$(mktemp -d)
trap 'rm -f "$staging/database.dump" "$staging/keys.tar"; rmdir "$staging"' EXIT
docker compose exec -T db pg_dump -U life -d life -Fc > "$staging/database.dump"
docker compose exec -T app tar -C /state/keys -cf - . > "$staging/keys.tar"
(cd "$staging" && restic backup --tag daglicht database.dump keys.tar)
restic forget --tag daglicht --group-by host,tags --keep-daily 14 --keep-weekly 8 --keep-monthly 12
