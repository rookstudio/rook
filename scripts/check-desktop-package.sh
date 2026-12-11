#!/usr/bin/env bash
# Hermetic layout/version check for the packaged Linux desktop. Pass --build to
# build the package first; otherwise use artifacts/rook-desktop-linux-x64.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [ "${1:-}" = "--build" ]; then
  "$root/scripts/package-desktop.sh" >/dev/null
  shift
fi
package="${1:-$root/artifacts/rook-desktop-linux-x64}"
[ -d "$package" ] || {
  printf 'Desktop package missing: %s\n' "$package" >&2
  exit 1
}

for file in VERSION run.sh rookd rl rook_desktop rook.desktop rook.svg; do
  [ -e "$package/$file" ] || {
    printf 'Desktop package is missing %s\n' "$file" >&2
    exit 1
  }
done
[ -f "$package/modules/accounts/module.json" ] || {
  printf 'Desktop package is missing the platform account module\n' >&2
  exit 1
}
[ -f "$package/modules/library/module.json" ] || {
  printf 'Desktop package is missing the library module\n' >&2
  exit 1
}
[ -f "$package/modules/library.local/module.json" ] || {
  printf 'Desktop package is missing the local library module\n' >&2
  exit 1
}
[ ! -e "$package/modules/minecraft" ] || {
  printf 'Desktop package must not bundle a game module\n' >&2
  exit 1
}
version="$(cat "$package/VERSION")"
daemon_version="$("$package/rookd" --version | awk '{print $2}')"
[ "$daemon_version" = "$version" ] || {
  printf 'daemon %s != package %s\n' "$daemon_version" "$version" >&2
  exit 1
}
git_commit="$(git -C "$root" rev-parse --short HEAD 2>/dev/null || printf unknown)"
printf 'desktop package OK: %s (daemon %s, commit %s)\n' "$version" "$daemon_version" "$git_commit"
