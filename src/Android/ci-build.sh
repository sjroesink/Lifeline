#!/usr/bin/env bash
set -euo pipefail

# Retry a transient repository failure once. Compilation and lint failures keep their original result.
log=$(mktemp)
trap 'rm -f -- "$log"' EXIT
if ./gradlew "$@" 2>&1 | tee "$log"; then
  exit 0
else
  result=$?
fi
if grep -Eq 'could not resolve plugin artifact|Could not (GET|HEAD).*https?://|Connection reset by peer' "$log"; then
  echo 'Retrying the Gradle dependency resolution after ten seconds.'
  sleep 10
  ./gradlew --refresh-dependencies --info "$@"
else
  exit "$result"
fi
