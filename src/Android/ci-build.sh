#!/usr/bin/env bash
set -euo pipefail

log=$(mktemp)
trap 'rm -f -- "$log"' EXIT

run_gradle() {
  ./gradlew --console=plain "$@" 2>&1 | tee "$log"
}

for argument in "$@"; do
  if [[ "$argument" == --offline ]]; then
    run_gradle "$@"
    exit 0
  fi
done

if [[ "${LIFELINE_GRADLE_CACHE_HIT:-}" == true ]]; then
  echo 'Running Gradle with cached dependencies.'
  run_gradle --offline "$@" && exit 0
  result=$?
  if ! grep -Eq 'No cached .*offline mode|could not resolve plugin artifact' "$log"; then
    exit "$result"
  fi
  echo 'The Gradle dependency cache is incomplete. Resolving missing dependencies online.'
fi

# Gradle's plugin error can omit the HTTP status from the failure summary.
for delay in 0 15 45; do
  if (( delay > 0 )); then
    echo "Retrying Gradle dependency resolution after ${delay} seconds."
    sleep "$delay"
  fi
  run_gradle --info "$@" && exit 0
  result=$?
  if ! grep -Eiq 'could not resolve (plugin artifact|all (files|artifacts|dependencies))|could not (get|head).*https?://' "$log" ||
    ! grep -Eiq '(HTTP/[0-9.]+|status code) (408|429|500|502|503|504)\b|Connection reset by peer|Read timed out|Connect timed out' "$log"; then
    break
  fi
done
exit "$result"
