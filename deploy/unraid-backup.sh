#!/bin/sh
set -eu
umask 077
script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
case ${1:-} in ''|--due) ;; *) echo 'Usage: unraid-backup.sh [--due]' >&2; exit 2;; esac
state=${LIFE_BACKUP_STATE:-/mnt/user/system/lifeline-backup}
appdata=${LIFE_APPDATA:-/mnt/user/appdata/lifeline}
export RESTIC_REPOSITORY=${RESTIC_REPOSITORY:-/mnt/user/backup/lifeline/repository}
export RESTIC_PASSWORD_FILE=${RESTIC_PASSWORD_FILE:-$state/restic-password}
export COMPOSE_PROJECT_NAME=${COMPOSE_PROJECT_NAME:-lifeline}
export COMPOSE_FILE=${COMPOSE_FILE:-$appdata/docker-compose.yml}
export COMPOSE_ENV_FILES=${COMPOSE_ENV_FILES:-$appdata/.env}
export LIFE_BACKUP_COMPOSE_FILE="$COMPOSE_FILE" LIFE_BACKUP_ENV_FILE="$COMPOSE_ENV_FILES"
export TMPDIR="$state/tmp" RESTIC_CACHE_DIR="$state/cache" PATH="$state/bin:$PATH"
mkdir -p "$TMPDIR" "$RESTIC_CACHE_DIR"
# Serialize the dump and retention pass when the scheduled and manual jobs overlap.
exec 9>"$state/backup.lock"
flock -w 120 9
today=$(date +%F)
if [ "${1:-}" = --due ]; then
  if [ -f "$state/last-success-day" ] && [ "$(cat "$state/last-success-day")" = "$today" ]; then exit 0; fi
  case $(date +%H) in 00|01) exit 0;; esac
fi
sh "$script_dir/backup.sh"
printf '%s\n' "$today" > "$state/last-success-day"
