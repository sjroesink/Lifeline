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
app_image() { docker container inspect --format '{{.Image}}' "$(docker compose ps -q app)"; }
ready() {
  curl --retry 20 --retry-all-errors --retry-delay 2 -fsS "http://127.0.0.1:$1/health/ready"
}
# The first backup predates a simulated upgrade. Its image exists only on this runner.
fixture_image=lifeline-drill:before-upgrade
fixture_container=$(docker create "$LIFELINE_IMAGE")
docker commit --change 'LABEL life.restore.fixture="before-upgrade"' "$fixture_container" "$fixture_image"
docker rm "$fixture_container"
LIFELINE_IMAGE="$fixture_image" docker compose up -d --no-deps --no-build --pull never app
ready 5080
original_image=$(app_image)
sql <<'SQL'
INSERT INTO mobile_devices(id,label,token_hash) VALUES
('30000000-0000-4000-8000-000000000003','Test phone',decode(repeat('ab',32),'hex'));
INSERT INTO mobile_pairing VALUES (true,'Test code',decode(repeat('cd',32),'hex'),now()+interval '10 minutes')
ON CONFLICT (singleton) DO UPDATE SET code_hash=excluded.code_hash;
INSERT INTO route_points
SELECT gen_random_uuid(),gen_random_uuid(),'30000000-0000-4000-8000-000000000004',
       ms,ms,ms,0,0,5,'fixture',true,'MOVING',30,false,'UTC',false,gen_random_uuid(),now()
FROM unnest(ARRAY[1735819200000,1735905600000]::bigint[]) AS ms;
INSERT INTO screen_intervals
SELECT gen_random_uuid(),gen_random_uuid(),ms,ms+60000,true,gen_random_uuid(),now()
FROM unnest(ARRAY[1735819200000,1735905600000]::bigint[]) AS ms;
INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,next_run)
VALUES ('30000000-0000-4000-8000-000000000001','garmin','Restore drill','https://fixture.invalid','','',60,'2025-01-01','2025-01-01','infinity');
INSERT INTO nights(source_id,day,seconds,score)
VALUES ('30000000-0000-4000-8000-000000000001','2025-01-02',25200,82);
INSERT INTO nights(source_id,day,seconds)
SELECT '30000000-0000-4000-8000-000000000001',date '2007-02-01'+i,60*(400+i)
FROM generate_series(0,4) i;
SQL
base='http://127.0.0.1:5080/api/v1'
request=(curl --fail --silent --show-error -b "$scratch/session" -H 'X-Life-Request: 1' -H 'Content-Type: application/json')
jq -n --arg password "$LIFE_TEST_PASSWORD" '{password:$password}' |
  "${request[@]}" -c "$scratch/session" -d @- "$base/login"
sleep_summary() {
  "${request[@]}" "$base/analyses/periods?from=2007-02-01&to=2007-02-05" |
    jq -ceS '.selected.metrics[] | select(.key == "sleep" and .unit == "min" and .n == 5 and .median == 402)'
}
original_summary=$(sleep_summary)
keep=$(cat /proc/sys/kernel/random/uuid)
erase=$(cat /proc/sys/kernel/random/uuid)
for id in "$keep" "$erase"; do
  jq -n --arg id "$id" '{id:$id,type:"note",typeVersion:1,observedAt:"2025-01-02T12:00:00Z",recordedAt:"2025-01-02T12:00:01Z",zone:"UTC",values:{text:"Synthetic recovery check"}}' |
    "${request[@]}" -d @- "$base/entries" > /dev/null
done
before=$(sql -c "SELECT original_hash FROM entries WHERE id='$keep'")
[[ -n "$before" ]]
photo_keep=$(cat /proc/sys/kernel/random/uuid)
photo_remove=$(cat /proc/sys/kernel/random/uuid)
meal=$(jq -nc '{type:"meal",typeVersion:1,observedAt:"2025-01-02T12:00:00Z",recordedAt:"2025-01-02T12:01:00Z",zone:"UTC",values:{name:"Fixture meal",moment:"Lunch"}}')
for id in "$photo_keep" "$photo_remove"; do
  jq -c --arg id "$id" '. + {id:$id, photo:{width:1,height:1,rgb:"AQID"}}' <<< "$meal" |
    "${request[@]}" -d @- "$base/entries" > /dev/null
done
photo_hash=$("${request[@]}" "$base/entries/$photo_keep/photo" | sha256sum)

cat > "$scratch/timeline.json" <<'JSON'
{
  "semanticSegments": [
    {"startTime":"2025-01-02T10:00:00Z","endTime":"2025-01-02T11:00:00Z",
     "visit":{"topCandidate":{"name":"Fixture erased visit","placeLocation":{"latLng":"43.73°, 7.42°"}}}},
    {"startTime":"2025-01-03T10:00:00Z","endTime":"2025-01-03T11:00:00Z",
     "visit":{"topCandidate":{"name":"Fixture retained visit","placeLocation":{"latLng":"43.74°, 7.43°"}}}},
    {"startTime":"2025-01-03T11:00:00Z","endTime":"2025-01-03T12:00:00Z",
     "activity":{"start":{"latLng":"43.74°, 7.43°"},"end":{"latLng":"43.75°, 7.44°"},"topCandidate":{"type":"IN_BUS"}}},
    {"startTime":"2025-01-03T13:00:00Z","endTime":"2025-01-03T13:30:00Z",
     "visit":{"topCandidate":{"name":"Fixture single erasure","placeLocation":{"latLng":"43.76°, 7.45°"}}}}
  ]
}
JSON
google="$base/location-history/google"
digest=$("${request[@]}" --data-binary "@$scratch/timeline.json" "$google/preview" |
  jq -er 'select(.importable == 4).digest')
"${request[@]}" -H "If-Match: \"$digest\"" --data-binary "@$scratch/timeline.json" "$google/import" > /dev/null
location_day() { "${request[@]}" "$base/location-history/day?day=$1"; }
correct_visit() {
  local day=$1 name=$2 arrival=$3
  location_day "$day" |
    jq -ce --arg day "$day" --arg name "$name" --arg arrival "$arrival" '
      .google[] | select(.placeName == $name) |
      ($arrival | fromdateiso8601) as $at |
      {day:$day,visitId:.id,arrivalMs:($at*1000),departureMs:(($at+3600)*1000)}' |
    "${request[@]}" -d @- "$base/location-history/visit-time" > /dev/null
}
correct_visit 2025-01-02 'Fixture erased visit' '2025-01-03T09:00:00Z'
correct_visit 2025-01-03 'Fixture retained visit' '2025-01-03T10:05:00Z'
location_day 2025-01-03 |
  jq -c '.google[] | select(.kind == "visit") |
    {day:"2025-01-03",visitId:.id,revision:.visitName.revision,latitude:43.72,longitude:7.41}' |
  while IFS= read -r visit; do
    "${request[@]}" -d "$visit" "$base/location-history/visit-position" > /dev/null
  done
location_day 2025-01-03 |
  jq -ce '.google[] | select(.placeName == "Fixture retained visit") |
    {day:"2025-01-03",visitId:.id,revision:.visitName.revision,name:.placeName,reuseName:true}' |
  "${request[@]}" -d @- "$base/location-history/visit-name" > /dev/null
location_day 2025-01-03 |
  jq -ce '.google[] | select(.kind == "trip") | {day:"2025-01-03",tripId:.id,mode:"IN_TRAIN"}' |
  "${request[@]}" -d @- "$base/location-history/trip-mode" > /dev/null
location_day 2025-01-03 | jq -e 'any(.google[]; .placeName == "Fixture erased visit" and .visitName.position.latitude == 43.72)'
retained_locations() {
  location_day 2025-01-03 |
    jq -ceS '[.google[] | select(
      (.placeName == "Fixture retained visit" and .visitName.arrivalMs == (.startMs + 300000)
        and .visitName.departureMs == (.endMs + 300000)
        and .latitude == 43.74 and .visitName.position == {latitude:43.72,longitude:7.41}
        and .visitName.reuseName == true)
      or (.kind == "trip" and .category == "IN_BUS" and .tripMode.mode == "IN_TRAIN")
    )] | select(length == 2)'
}
original_locations=$(retained_locations)
retained_trip=30000000-0000-4000-8000-000000000005
erased_trip=30000000-0000-4000-8000-000000000006
manual_trips="$base/location-history/manual-trips"
trip_fixture() {
  jq -cn --arg id "$1" --arg name "$2" '{id:$id,name:$name,mode:"CYCLING",
    startMs:1735905600000,endMs:1735907400000,latitude:43.72,longitude:7.41,
    endLatitude:43.74,endLongitude:7.43}'
}
original_trip=$(trip_fixture "$retained_trip" 'Fixture retained manual trip' |
  "${request[@]}" -d @- "$manual_trips" | jq -ceS 'select(.mode == "CYCLING")')
trip_to_erase=$(trip_fixture "$erased_trip" 'Fixture erased manual trip' |
  "${request[@]}" -d @- "$manual_trips")
"${request[@]}" "$base/location-history/month?month=2025-01-01" |
  jq -e 'any(.days[]; .day == 2 and .phone) and any(.days[]; .day == 3 and .phone and .google)'

if RESTIC_REPOSITORY="$scratch/missing" sh deploy/backup.sh; then
  echo 'A missing restic repository must fail the backup.' >&2; exit 1
fi
"${request[@]}" "$base/maintenance/backup-status" | jq -e '.lastBackupAt == null and .lastVerifiedRestoreAt == null'
unraid_backup() {
  LIFE_BACKUP_STATE="$scratch/unraid-state" COMPOSE_FILE="$PWD/compose.yaml" COMPOSE_ENV_FILES="$PWD/.env" sh deploy/unraid-backup.sh "$@"
}
unraid_backup
unraid_backup --due
[[ $(restic snapshots --json | jq length) == 1 ]]
# Preserve the first same-day snapshot across the production retention policy.
first=$(restic snapshots --json | jq -er '.[0].id')
restic dump "$first" /compose.yaml | cmp - compose.yaml
restic dump "$first" /owner.env | cmp - .env
restic tag --add drill-baseline "$first"
snapshot=$(restic snapshots --json --tag drill-baseline | jq -er '.[0].id')
[[ $(restic dump "$snapshot" /app-image.id) == "$original_image" ]]
captured=$(restic dump "$snapshot" /backup-time)
"${request[@]}" "$base/maintenance/backup-status" | jq -e --arg captured "$captured" \
  '.lastBackupAt == $captured and .lastVerifiedRestoreAt == null'
docker compose up -d --no-build --no-deps --pull never app
ready 5080
[[ $(app_image) != "$original_image" ]]
docker image rm "$fixture_image"
if docker image inspect "$original_image" >/dev/null 2>&1; then
  echo 'The restore fixture image must be absent before recovery.' >&2
  exit 1
fi
"${request[@]}" -X DELETE -H 'If-Match: "1"' "$base/entries/$erase"
read -r google_record google_revision <<< "$(location_day 2025-01-03 |
  jq -er '.google[] | select(.placeName == "Fixture single erasure") | [.id, (.visitName.revision // .id)] | @tsv')"
"${request[@]}" -X DELETE -H "If-Match: \"$google_revision\"" "$base/location-history/google/records/$google_record"
jq -ce '.startMs -= 86400000 | .endMs -= 86400000' <<< "$trip_to_erase" |
  "${request[@]}" -d @- "$manual_trips" > /dev/null
"${request[@]}" -d '{"from":"2025-01-02","to":"2025-01-02"}' "$base/routes/erase"
"${request[@]}" -d '{"from":"2025-01-02","to":"2025-01-02"}' "$base/screen/erase"
jq -c --arg id "$photo_remove" '. + {id:$id,removePhoto:true}' <<< "$meal" |
  "${request[@]}" -X PATCH -H 'If-Match: "1"' -d @- "$base/entries/$photo_remove" > /dev/null
bash tests/scheduled-backup.sh
restic check --read-data

export COMPOSE_PROJECT_NAME=lifeline-ci-recovery LIFE_PORT=5081
start=$SECONDS
LIFE_DRILL_SOURCE_PROJECT=lifeline-ci LIFE_DRILL_SOURCE_CONTEXT=default sh deploy/restore.sh "$snapshot"
base='http://127.0.0.1:5081/api/v1'
ready 5081
"${request[@]}" "$base/maintenance/backup-status" | jq -e '.lastBackupAt == null and .lastVerifiedRestoreAt == null'
"${request[@]}" "http://127.0.0.1:5080/api/v1/maintenance/backup-status" | jq -e --arg captured "$captured" \
  '.verifiedSnapshotAt == $captured and .lastVerifiedRestoreAt != null and .lastBackupAt >= $captured'
[[ $(sql -c "SELECT count(*) FROM mobile_devices") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM mobile_pairing") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM route_points WHERE observed_ms=1735819200000") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM route_points WHERE observed_ms=1735905600000") == 1 ]]
[[ $(sql -c "SELECT count(*) FROM screen_intervals WHERE start_ms=1735819200000") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM screen_intervals WHERE start_ms=1735905600000") == 1 ]]
[[ $(sql -c "SELECT count(*) FROM erased_route_periods WHERE 1735819200000>=start_ms AND 1735819200000<end_ms") == 1 ]]
[[ $(retained_locations) == "$original_locations" ]]
location_day 2025-01-02 | jq -e '.google | length == 0'
location_day 2025-01-03 | jq -e 'all(.google[]; .placeName != "Fixture erased visit" and .placeName != "Fixture single erasure")'
[[ $(location_day 2025-01-03 | jq -ceS '.manualTrips | select(length == 1) | .[0]') == "$original_trip" ]]
[[ $(sql -c "SELECT count(*) FROM erased_manual_trips WHERE id='$erased_trip'") == 1 ]]
"${request[@]}" --data-binary "@$scratch/timeline.json" "$base/location-history/google/preview" |
  jq -e '.excluded == 2 and .duplicates == 2 and .importable == 0'
"${request[@]}" "$base/location-history/month?month=2025-01-01" |
  jq -e 'any(.days[]; .day == 2 and .erased and (.phone | not) and (.google | not)) and
    any(.days[]; .day == 3 and .phone and .google)'
[[ $(app_image) == "$original_image" ]]
[[ $(sleep_summary) == "$original_summary" ]]
# The original session also verifies that the application restored its encryption keys.
"${request[@]}" "$base/days/2025-01-02" | jq -e '.night.seconds == 25200 and .night.score == 82'
[[ $(sql -c "SELECT original_hash FROM entries WHERE id='$keep'") == "$before" ]]
[[ $(sql -c "SELECT count(*) FROM entries WHERE id='$erase'") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM erased_entries WHERE id='$erase'") == 1 ]]
[[ $(sql -c "SELECT paused FROM sources WHERE label='Restore drill'") == t ]]
[[ $("${request[@]}" "$base/entries/$photo_keep/photo" | sha256sum) == "$photo_hash" ]]
[[ $(sql -c "SELECT count(*) FROM meal_photos WHERE entry_id='$photo_remove'") == 0 ]]
[[ $(sql -c "SELECT count(*) FROM entries WHERE id='$photo_remove'") == 1 ]]
echo "Encrypted restore verified on empty volumes in $((SECONDS-start)) seconds."
echo 'Recovered location corrections and applied an erasure to a visit that had moved to another day.'
echo 'Recovered the surviving visit and trip and kept an individually erased Google visit out of the timeline and reimport.'
echo 'Recovered the retained manual trip and honored a later erasure after the other trip moved to a different day.'
echo 'Recovered the exact pre-upgrade image from the snapshot with the deployment tag pointing at its successor.'

# Backups created before image archival contain only the dump and key volume.
mkdir "$scratch/legacy"
restic dump "$snapshot" /database.dump > "$scratch/legacy/database.dump"
restic dump "$snapshot" /keys.tar > "$scratch/legacy/keys.tar"
(cd "$scratch/legacy" && restic backup --tag drill-legacy database.dump keys.tar)
legacy=$(restic snapshots --json --tag drill-legacy | jq -er '.[0].id')
export COMPOSE_PROJECT_NAME=lifeline-ci-legacy LIFE_PORT=5082
sh deploy/restore.sh "$legacy"
ready 5082
[[ $(app_image) == "$(docker image inspect --format '{{.Id}}' "$LIFELINE_IMAGE")" ]]
[[ $(sql -c "SELECT original_hash FROM entries WHERE id='$keep'") == "$before" ]]
[[ $(sql -c "SELECT count(*) FROM entries WHERE id='$erase'") == 0 ]]
echo 'Legacy snapshot recovered with the configured application and subsequent erasures.'
