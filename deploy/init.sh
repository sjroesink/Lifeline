#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
umask 077
if [ -e .env ]; then echo '.env already exists.' >&2; exit 1; fi
# noclobber also protects concurrent first-time setup.
set -C
db_password=$(openssl rand -hex 32)
owner_password=$(openssl rand -hex 24)
cat > .env <<EOF
POSTGRES_PASSWORD=$db_password
OWNER_PASSWORD=$owner_password
LIFE_ZONE=Europe/Amsterdam
LIFE_PORT=5080
LOCAL_HTTP=false
HA_URL=
EOF
printf '%s\n' 'Configuration created. The owner password is in .env.'
