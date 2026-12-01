#!/bin/sh
set -eu
app_dir=$(CDPATH= cd -P -- "$(dirname -- "$0")" && pwd)
exec "$app_dir/app/Gdterm.Desktop" "$@"
