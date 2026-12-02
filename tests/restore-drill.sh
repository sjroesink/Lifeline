#!/usr/bin/env bash
set -euo pipefail

# Only the disposable release runner can seed this database.
[[ ${GITHUB_ACTIONS:-} == true && ${COMPOSE_PROJECT_NAME:-} == lifeline-ci ]]
cd "$(dirname "$0")/.."
umask 077
scratch=$(mktemp -d)
export RESTIC_REPOSITORY="$scratch/repository" RESTIC_PASSWORD_FILE="$scratch/password"
openssl rand -hex 32 > "$RESTIC_PASSWORD_FILE"
restic init

sql() { docker compose exec -T db psql -X -v ON_ERROR_STOP=1 -At -U life -d life "$@"; }
sql <<'SQL'
INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,next_run)
VALUES ('30000000-0000-4000-8000-000000000001','garmin','Restore drill','https://fixture.invalid','','',60,'2025-01-01','2025-01-01','infinity');
INSERT INTO nights(source_id,day,seconds,score)
VALUES ('30000000-0000-4000-8000-000000000001','2025-01-02',25200,82);
SQL
base='http://127.0.0.1:5080/api/v1'
request=(curl --fail --silent --show-error -b "$scratch/session" -H 'X-Life-Request: 1' -H 'Content-Type: application/json')
jq -n --arg password "$LIFE_TEST_PASSWORD" '{password:$password}' |
  "${request[@]}" -c "$scratch/session" -d @- "$base/login"
keep=$(cat /proc/sys/kernel/random/uuid)
erase=$(cat /proc/sys/kernel/random/uuid)
for id in "$keep" "$erase"; do
  jq -n --arg id "$id" '{id:$id,type:"note",typeVersion:1,observedAt:"2025-01-02T12:00:00Z",recordedAt:"2025-01-02T12:00:01Z",zone:"UTC",values:{text:"Synthetic recovery check"}}' |
    "${request[@]}" -d @- "$base/entries" > /dev/null
done
before=$(sql -c "SELECT original_hash FROM entries WHERE id='$keep'")
[[ -n "$before" ]]
sh deploy/backup.sh
# Preserve the first same-day snapshot across the production retention policy.
first=$(restic snapshots --json | jq -er '.[0].id')
restic tag --add drill-baseline "$first"
snapshot=$(restic snapshots --json --tag drill-baseline | jq -er '.[0].id')
"${request[@]}" -X DELETE -H 'If-Match: "1"' "$base/entries/$erase"
sh deploy/backup.sh
restic check --read-data

export COMPOSE_PROJECT_NAME=lifeline-ci-recovery LIFE_PORT=5081
start=$SECONDS
sh deploy/restore.sh "$snapshot"
base='http://127.0.0.1:5081/api/v1'
curl --retry 20 --retry-all-errors --retry-delay 2 -fsS http://127.0.0.1:5081/health/ready
# The original session also verifies that the application restored its encryption keys.
"${request[@]}" "$base/days/2025-01-02" | jq -e '.night.seconds == 25200 and .night.score == 82'
[[ $(sql -c "SELECT original_hash FROM entries WHERE id='$keep'") == "$before" ]]
[[ $(sql -c "SELECT count(*) FROM entries WHERE id='$erase'") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM erased_entries WHERE id='$erase'") == 1 ]]
[[ $(sql -c "SELECT paused FROM sources WHERE label='Restore drill'") == t ]]
echo "Encrypted restore verified on empty volumes in $((SECONDS-start)) seconds."
