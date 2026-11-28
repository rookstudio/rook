#!/usr/bin/env bash
# User-level install/uninstall for the packaged Linux desktop. It never touches
# product data under XDG_DATA_HOME/relauncher state: that is the CLI/daemon's.
set -euo pipefail

data="${XDG_DATA_HOME:-$HOME/.local/share}"
# The immutable bundle lives one level below the product data root. User-installed game modules
# live in `$data/relauncher/user-modules`, so replacing this directory never deletes them.
app="$data/relauncher/app"
desktop="$data/applications/relauncher.desktop"
icon="$data/icons/hicolor/scalable/apps/relauncher.svg"

if [ "${1:-}" = "--uninstall" ] || [ "${2:-}" = "--uninstall" ]; then
  rm -f "$desktop" "$icon"
  rm -rf "$app"
  command -v update-desktop-database >/dev/null 2>&1 && \
    update-desktop-database "$data/applications" >/dev/null 2>&1 || true
  printf 'Removed ReLauncher desktop entry and bundle. User game modules and data were preserved.\n'
  exit 0
fi

source="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)}"
[ -f "$source/VERSION" ] && [ -x "$source/run.sh" ] || {
  printf 'Usage: %s <packaged-directory>  (or --uninstall)\n' "$0" >&2
  exit 1
}

rm -rf "$app"
mkdir -p "$(dirname "$app")" "$(dirname "$desktop")" "$(dirname "$icon")"
cp -a "$source" "$app"
sed \
  -e "s|^Exec=.*|Exec=$app/run.sh|" \
  -e "s|^Icon=.*|Icon=$icon|" \
  "$source/relauncher.desktop" >"$desktop"
install -m644 "$source/relauncher.svg" "$icon"
chmod +x "$app/run.sh" "$app/relauncher_desktop" "$app/relaunchd" "$app/rl"
command -v update-desktop-database >/dev/null 2>&1 && \
  update-desktop-database "$(dirname "$desktop")" >/dev/null 2>&1 || true
printf 'Installed ReLauncher %s at %s\n' "$(cat "$app/VERSION")" "$app"
printf 'Desktop entry: %s\n' "$desktop"
