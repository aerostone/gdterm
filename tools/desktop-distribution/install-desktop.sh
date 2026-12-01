#!/bin/sh
# Install a launcher for this extracted package, never the application or its data.
set -eu
case "${1-}" in
    --install|--uninstall) action=$1 ;;
    *) printf '%s\n' 'Usage: install-desktop.sh --install|--uninstall' >&2; exit 2 ;;
esac
[ "$#" -eq 1 ] || exit 2
app_dir=$(CDPATH= cd -P -- "$(dirname -- "$0")" && pwd)
data_home=${XDG_DATA_HOME:-${HOME:?HOME is required}/.local/share}
case "$data_home" in /*) ;; *) printf '%s\n' 'XDG_DATA_HOME must be absolute.' >&2; exit 1 ;; esac
carriage_return=$(printf '\r')
case "$app_dir$data_home" in *'
'*|*"$carriage_return"*) printf '%s\n' 'Launcher paths cannot contain line breaks.' >&2; exit 1 ;; esac
applications=$data_home/applications
entry=$applications/gdterm.desktop
if [ "$action" = --uninstall ] && [ ! -e "$entry" ] && [ ! -L "$entry" ]; then exit 0; fi
mkdir -p -- "$applications"
if [ -L "$entry" ] || { [ -e "$entry" ] && [ ! -f "$entry" ]; }; then
    printf '%s\n' 'Refusing to replace an existing non-regular menu entry.' >&2; exit 1
fi
draft=$(mktemp "$applications/.gdterm-menu.XXXXXX")
trap 'rm -f -- "$draft"' 0
trap 'exit 1' HUP INT TERM
# Exec is a key-file string followed by shell-style argument parsing.
# Escape quotes, dollars and backticks at both layers; literal backslashes need four.
escape_value() { printf '%s' "$1" | sed 's/\\/\\\\/g'; }
exec_path=$(printf '%s' "$app_dir/gdterm" | sed 's/\\/\\\\\\\\/g; s/"/\\\\"/g; s/\$/\\\\$/g; s/`/\\\\`/g; s/%/%%/g')
{
    printf '%s\n' '[Desktop Entry]' 'Version=1.0' 'Type=Application' 'Name=gdterm'
    # Keep the executable token stable: GLib's discovery checks do not expand %%.
    # sh receives a script filename, never a -c command string.
    printf 'Exec=/bin/sh "%s"\n' "$exec_path"
    printf 'Icon=%s\n' "$(escape_value "$app_dir/gdterm.png")"
    printf '%s\n' 'Terminal=false' 'Categories=Network;RemoteAccess;' 'StartupNotify=true'
} > "$draft"
chmod 644 "$draft"
if [ -e "$entry" ]; then
    if ! cmp -s -- "$draft" "$entry"; then
        printf '%s\n' 'Another gdterm menu entry exists; uninstall it from its original package first.' >&2; exit 1
    fi
    if [ "$action" = --uninstall ]; then rm -- "$entry"; fi
elif [ "$action" = --install ]; then
    # A hard link publishes atomically without overwriting a concurrently created entry.
    ln -- "$draft" "$entry"
fi
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$applications" || true
fi
printf '%s\n' "$action: $entry"
