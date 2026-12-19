#!/usr/bin/env bash
# Hermetic install -> signed update -> verify smoke. The update archive contains an extra marker
# under modules/ so success proves the CLI tree was replaced, not merely that the command exited.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
archive="${1:-$root/artifacts/rl-linux-x64.tar.gz}"
[ -f "$archive" ] || { printf 'archive missing: %s\n' "$archive" >&2; exit 1; }
for command in jq openssl sha256sum tar; do
    command -v "$command" >/dev/null || {
        printf 'check-release-update: %s is required\n' "$command" >&2
        exit 1
    }
done

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/home" "$tmp/data" "$tmp/config" "$tmp/cache" "$tmp/runtime" \
    "$tmp/update/tree"
run() {
    env HOME="$tmp/home" XDG_DATA_HOME="$tmp/data" XDG_CONFIG_HOME="$tmp/config" \
        XDG_CACHE_HOME="$tmp/cache" XDG_RUNTIME_DIR="$tmp/runtime" \
        PATH="$tmp/home/.local/bin:$PATH" "$@"
}

run "$root/scripts/install.sh" "$archive" >/dev/null
run rl --version >/dev/null

# Build a distinct signed update archive, retaining the installed binary and modules plus a marker
# that only a real directory replacement can expose.
name="rl-linux-x64.tar.gz"
tar -xzf "$archive" -C "$tmp/update/tree"
: >"$tmp/update/tree/modules/release-update-marker"
# Reinstall the same signed release with --repair. The archive keeps the real single-file launcher
# and its external native libraries, so the smoke version binding and later update commands run
# against the actual binary shape.
version=$(run rl --version | awk '{print $2}')
mapfile -t update_entries < <(ls -A "$tmp/update/tree")
tar -C "$tmp/update/tree" -czf "$tmp/update/$name" "${update_entries[@]}"
digest=$(sha256sum "$tmp/update/$name" | awk '{print $1}')

# A synthetic desktop bundle exercises the same signed manifest, journaled swap and rollback
# for the separate desktop tree. Its shape matches the bundle contract validated by
# `rl update desktop`; no desktop package is built in this tree yet.
desktop_name="rook-desktop-linux-x64.tar.gz"
mkdir -p "$tmp/desktop/rook-desktop-linux-x64"
printf '%s\n' "$version" >"$tmp/desktop/rook-desktop-linux-x64/VERSION"
printf '#!/bin/sh\nexit 0\n' >"$tmp/desktop/rook-desktop-linux-x64/run.sh"
printf 'desktop\n' >"$tmp/desktop/rook-desktop-linux-x64/rook_desktop"
: >"$tmp/desktop/rook-desktop-linux-x64/desktop-update-marker"
tar -C "$tmp/desktop" -czf "$tmp/update/$desktop_name" rook-desktop-linux-x64
desktop_digest=$(sha256sum "$tmp/update/$desktop_name" | awk '{print $1}')
(cd "$tmp/update" && sha256sum "$name" "$desktop_name" >SHA256SUMS)

# Seed a desktop bundle with an older version; the desktop update is independent of the CLI tree.
mkdir -p "$tmp/data/rook/app"
printf '0.0.1\n' >"$tmp/data/rook/app/VERSION"
printf '#!/bin/sh\nexit 0\n' >"$tmp/data/rook/app/run.sh"
printf 'desktop\n' >"$tmp/data/rook/app/rook_desktop"
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/update/key.pem"
openssl pkey -in "$tmp/update/key.pem" -pubout -out "$tmp/update/public.pem"
openssl dgst -sha256 -sign "$tmp/update/key.pem" -out "$tmp/update/SHA256SUMS.sig" \
    "$tmp/update/SHA256SUMS"
jq -n \
    --arg version "$version" \
    --arg channel "stable" \
    --arg archive "$name" \
    --arg notes "release update smoke" \
    --arg sha256 "$digest" \
    --arg desktop "$desktop_name" \
    --arg desktop_sha256 "$desktop_digest" \
    '{version:$version,channel:$channel,archive:$archive,notes:$notes,sha256:$sha256,
      desktop:{archive:$desktop,sha256:$desktop_sha256}}' \
    >"$tmp/update/update.json"
openssl dgst -sha256 -sign "$tmp/update/key.pem" -out "$tmp/update/update.json.sig" \
    "$tmp/update/update.json"

update_env=(
    "RL_UPDATE_MANIFEST=$tmp/update/update.json"
    "RL_UPDATE_TRUST_KEY=$tmp/update/public.pem"
)
# The service reads the two variables from the environment; pass them explicitly to every run.
# --repair reinstalls the same signed version, so `available` is false here but verification must
# still succeed before the archive is trusted.
run env "${update_env[@]}" rl --json update check |
    jq -e '.data.verified == true and .data.available == false' >/dev/null
run env "${update_env[@]}" rl update apply --repair >/dev/null
[ -f "$tmp/data/rook/cli/modules/release-update-marker" ] || {
    printf 'signed update did not replace the CLI tree\n' >&2
    exit 1
}
run rl --version >/dev/null

# Desktop update and rollback use the same manifest and a journaled tree swap.
run env "${update_env[@]}" rl update desktop check | grep -q 'Available.*yes'
run env "${update_env[@]}" rl update desktop apply --stage >/dev/null
[ "$(cat "$tmp/data/rook/app/VERSION")" = "0.0.1" ] || {
    printf 'staged desktop update replaced the running tree too early\n' >&2
    exit 1
}
[ "$(cat "$tmp/data/rook/app.pending/VERSION")" = "$version" ] || {
    printf 'staged desktop update did not keep the signed VERSION\n' >&2
    exit 1
}
# The packaged desktop launcher performs this swap on the next launch; simulate it here.
mv "$tmp/data/rook/app" "$tmp/data/rook/app.previous"
mv "$tmp/data/rook/app.pending" "$tmp/data/rook/app"
[ "$(cat "$tmp/data/rook/app/VERSION")" = "$version" ] || {
    printf 'desktop pending swap did not install the signed VERSION\n' >&2
    exit 1
}
[ -f "$tmp/data/rook/app/desktop-update-marker" ] || {
    printf 'desktop pending swap did not replace the bundle\n' >&2
    exit 1
}
[ -f "$tmp/data/rook/cli/modules/release-update-marker" ] || {
    printf 'desktop update disturbed the CLI tree\n' >&2
    exit 1
}
run env "${update_env[@]}" rl update desktop rollback >/dev/null
[ "$(cat "$tmp/data/rook/app/VERSION")" = "0.0.1" ] || {
    printf 'desktop rollback did not restore the retained bundle\n' >&2
    exit 1
}

# CLI rollback runs through the relocated updater too; the repaired tree must leave the previous
# artifact and the retained tree must no longer carry the update marker.
run env "${update_env[@]}" rl update rollback >/dev/null
[ ! -f "$tmp/data/rook/cli/modules/release-update-marker" ] || {
    printf 'CLI rollback did not restore the retained tree\n' >&2
    exit 1
}
run rl --version >/dev/null
run "$root/scripts/install.sh" --uninstall >/dev/null
printf 'signed install/update and desktop update smoke OK\n'
