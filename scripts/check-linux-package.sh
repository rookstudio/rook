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
# A pre-split install kept the CLI at `app/`; the installer must migrate it to `cli/` by rename.
mkdir -p "$tmp/data/rook/app"
: >"$tmp/data/rook/app/rl"
chmod +x "$tmp/data/rook/app/rl"
run "$root/scripts/install.sh" "$archive" >/dev/null
run rl --version >/dev/null
[ -x "$tmp/data/rook/cli/rl" ] || { printf 'first install has no rl\n' >&2; exit 1; }
[ ! -e "$tmp/data/rook/app" ] || { printf 'migration left the old app tree\n' >&2; exit 1; }
mkdir -p "$tmp/data/rook/user-modules/persisted-module"
if [ -n "$game_package" ]; then
  run rl module install "$game_package" >/dev/null
  run rl --no-color --help | grep -q 'minecraft'
fi
# Reinstall over the existing tree is the upgrade path; it must leave one working rl and keep
# separately installed game modules outside the replaced cli tree.
run "$root/scripts/install.sh" "$archive" >/dev/null
run rl --version >/dev/null
run rl --no-color --help | grep -q 'account'
[ -d "$tmp/data/rook/user-modules/persisted-module" ] || {
  printf 'reinstall deleted the user module root\n' >&2
  exit 1
}
if [ -n "$game_package" ]; then
  run rl --no-color --help | grep -q 'minecraft'
fi
run "$root/scripts/install.sh" --uninstall >/dev/null
[ ! -e "$tmp/data/rook/cli" ] || { printf 'uninstall left the cli tree\n' >&2; exit 1; }
[ ! -e "$tmp/data/rook/app" ] || { printf 'cli install created the desktop app tree\n' >&2; exit 1; }
[ ! -e "$tmp/home/.local/bin/rl" ] || { printf 'uninstall left the symlink\n' >&2; exit 1; }
[ -d "$tmp/data/rook/user-modules/persisted-module" ] || {
  printf 'uninstall deleted the user module root\n' >&2
  exit 1
}

# A signature over SHA256SUMS must make the installer refuse a modified archive even when the
# checksums travel with it. Generate a throwaway P-256 key, sign the sums, install, then corrupt
# one byte and require a failed install. The key lives only in $tmp and is never committed.
command -v openssl >/dev/null || {
  printf 'openssl is required to check release signature verification\n' >&2
  exit 1
}
signed="$tmp/signed"
tampered="$tmp/tampered"
mkdir -p "$signed" "$tampered"
name="$(basename "$archive")"
cp "$archive" "$signed/$name"
(cd "$signed" && sha256sum "$name" >SHA256SUMS)
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/release-key.pem"
openssl pkey -in "$tmp/release-key.pem" -pubout -out "$tmp/release-key-public.pem"
openssl dgst -sha256 -sign "$tmp/release-key.pem" -out "$signed/SHA256SUMS.sig" \
  "$signed/SHA256SUMS"
run env RL_UPDATE_TRUST_KEY="$tmp/release-key-public.pem" \
  "$root/scripts/install.sh" "$signed/$name" >/dev/null
run rl --version >/dev/null
run "$root/scripts/install.sh" --uninstall >/dev/null

# A rotation release keeps an old-signed SHA256SUMS.sig for existing clients and publishes the
# replacement-anchor signature as SHA256SUMS.sig.next. An installer that already embeds the new
# anchor must accept the alternate signature even though the primary does not verify.
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/next-release-key.pem"
openssl pkey -in "$tmp/next-release-key.pem" -pubout -out "$tmp/next-release-key-public.pem"
openssl dgst -sha256 -sign "$tmp/next-release-key.pem" \
  -out "$signed/SHA256SUMS.sig.next" "$signed/SHA256SUMS"
run env RL_UPDATE_TRUST_KEY="$tmp/next-release-key-public.pem" \
  "$root/scripts/install.sh" "$signed/$name" >/dev/null
run rl --version >/dev/null
run "$root/scripts/install.sh" --uninstall >/dev/null

cp "$signed/$name" "$signed/SHA256SUMS" "$signed/SHA256SUMS.sig" "$tampered/"
printf '#' >>"$tampered/$name"
if run env RL_UPDATE_TRUST_KEY="$tmp/release-key-public.pem" \
  "$root/scripts/install.sh" "$tampered/$name" >/dev/null 2>&1; then
  printf 'a tampered archive with signed checksums was accepted\n' >&2
  exit 1
fi
[ ! -e "$tmp/data/rook/cli" ] || {
  printf 'rejected install still wrote the cli tree\n' >&2
  exit 1
}
printf 'signed release verification OK\n'
printf 'linux package install/upgrade/uninstall OK\n'
