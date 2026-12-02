#!/usr/bin/env bash
set -euo pipefail

# Exercise the deployed user units only on the disposable Linux release runner.
[[ ${GITHUB_ACTIONS:-} == true && ${COMPOSE_PROJECT_NAME:-} == lifeline-ci ]]
cd "$(dirname "$0")/.."
umask 077
export XDG_RUNTIME_DIR="/run/user/$(id -u)"
export DBUS_SESSION_BUS_ADDRESS="unix:path=$XDG_RUNTIME_DIR/bus"
sudo loginctl enable-linger "$(id -un)"
sudo systemctl start "user@$(id -u).service"
units="$XDG_RUNTIME_DIR/systemd/user"
install -d "$units/lifeline-backup.service.d" "$units/lifeline-backup.timer.d"
install -m 644 deploy/systemd/lifeline-backup.service deploy/systemd/lifeline-backup.timer "$units/"
settings=$(mktemp)
trap 'rm -f "$settings"' EXIT
printf 'RESTIC_REPOSITORY=%s\nRESTIC_PASSWORD_FILE=%s\nCOMPOSE_PROJECT_NAME=%s\n' \
  "$RESTIC_REPOSITORY" "$RESTIC_PASSWORD_FILE" "$COMPOSE_PROJECT_NAME" > "$settings"
printf '[Service]\nWorkingDirectory=%s\nEnvironmentFile=\nEnvironmentFile=%s\n' \
  "$PWD" "$settings" > "$units/lifeline-backup.service.d/fixture.conf"
# Keep the nightly calendar and also trigger once during this release run.
printf '[Timer]\nOnActiveSec=2s\nAccuracySec=1s\n' > "$units/lifeline-backup.timer.d/fixture.conf"
systemctl --user daemon-reload
systemd-analyze --user verify "$units/lifeline-backup.service" "$units/lifeline-backup.timer"
systemctl --user start lifeline-backup.timer
systemctl --user is-active --quiet lifeline-backup.timer
next=$(systemctl --user show lifeline-backup.timer -p NextElapseUSecRealtime --value)
[[ -n "$next" && "$next" != n/a ]]
for ((i=0; i<120; i++)); do
  finished=$(systemctl --user show lifeline-backup.service -p ExecMainExitTimestampMonotonic --value)
  [[ ${finished:-0} -gt 0 ]] && break
  sleep 1
done
[[ ${finished:-0} -gt 0 ]]
systemctl --user stop lifeline-backup.timer
if [[ $(systemctl --user show lifeline-backup.service -p Result --value) != success ]]; then
  journalctl --user -u lifeline-backup.service --no-pager -n 25
  exit 1
fi
printf 'Nightly backup service completed. Next scheduled calendar trigger was %s.\n' "$next"
