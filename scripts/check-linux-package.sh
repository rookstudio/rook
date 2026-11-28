#!/usr/bin/env bash
# Hermetic install -> upgrade -> uninstall check for the published Linux CLI archive.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
archive="${1:-$root/artifacts/rl-linux-x64.tar.gz}"
game_package="${2:-}"
[ -f "$archive" ] || { printf 'archive missing: %s\n' "$archive" >&2; exit 1; }
[ -z "$game_package" ] || [ -f "$game_package" ] || {
  printf 'game package missing: %s\n' "$game_package" >&2
  exit 1
}

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/home" "$tmp/data" "$tmp/config" "$tmp/cache" "$tmp/runtime"
run() {
  env HOME="$tmp/home" XDG_DATA_HOME="$tmp/data" XDG_CONFIG_HOME="$tmp/config" \
    XDG_CACHE_HOME="$tmp/cache" XDG_RUNTIME_DIR="$tmp/runtime" \
    DOTNET_ROOT=/nonexistent DOTNET_ROOT_X64=/nonexistent DOTNET_MULTILEVEL_LOOKUP=0 \
    DBUS_SESSION_BUS_ADDRESS=unix:path=/nonexistent RELIB_MICROSOFT_CLIENT_ID= \
    RL_MODULES= \
    PATH="$tmp/home/.local/bin:$PATH" "$@"
}
run "$root/scripts/install.sh" "$archive" >/dev/null
run rl --version >/dev/null
[ -x "$tmp/data/relauncher/app/rl" ] || { printf 'first install has no rl\n' >&2; exit 1; }
mkdir -p "$tmp/data/relauncher/user-modules/persisted-module"
if [ -n "$game_package" ]; then
  run rl module install "$game_package" >/dev/null
  run rl --no-color --help | grep -q 'minecraft'
fi
# Reinstall over the existing tree is the upgrade path; it must leave one working rl and keep
# separately installed game modules outside the replaced app tree.
run "$root/scripts/install.sh" "$archive" >/dev/null
run rl --version >/dev/null
run rl --no-color --help | grep -q 'account'
[ -d "$tmp/data/relauncher/user-modules/persisted-module" ] || {
  printf 'reinstall deleted the user module root\n' >&2
  exit 1
}
if [ -n "$game_package" ]; then
  run rl --no-color --help | grep -q 'minecraft'
fi
run "$root/scripts/install.sh" --uninstall >/dev/null
[ ! -e "$tmp/data/relauncher/app" ] || { printf 'uninstall left the app tree\n' >&2; exit 1; }
[ ! -e "$tmp/home/.local/bin/rl" ] || { printf 'uninstall left the symlink\n' >&2; exit 1; }
[ -d "$tmp/data/relauncher/user-modules/persisted-module" ] || {
  printf 'uninstall deleted the user module root\n' >&2
  exit 1
}
printf 'linux package install/upgrade/uninstall OK\n'
