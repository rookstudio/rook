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
tar -C "$tmp/update/tree" -czf "$tmp/update/$name" rl modules
(cd "$tmp/update" && sha256sum "$name" >SHA256SUMS)
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/update/key.pem"
openssl pkey -in "$tmp/update/key.pem" -pubout -out "$tmp/update/public.pem"
openssl dgst -sha256 -sign "$tmp/update/key.pem" -out "$tmp/update/SHA256SUMS.sig" \
    "$tmp/update/SHA256SUMS"
jq -n \
    --arg version "9.9.9" \
    --arg channel "stable" \
    --arg archive "$name" \
    --arg notes "release update smoke" \
    '{version:$version,channel:$channel,archive:$archive,notes:$notes}' \
    >"$tmp/update/update.json"
openssl dgst -sha256 -sign "$tmp/update/key.pem" -out "$tmp/update/update.json.sig" \
    "$tmp/update/update.json"

update_env=(
    "RL_UPDATE_MANIFEST=$tmp/update/update.json"
    "RL_RELEASE_TRUST_KEY=$tmp/update/public.pem"
)
# The service reads the two variables from the environment; pass them explicitly to every run.
run env "${update_env[@]}" rl --json update check |
    jq -e '.data.payload.available == true and .data.payload.verified == true' >/dev/null
run env "${update_env[@]}" rl update apply >/dev/null
[ -f "$tmp/data/relauncher/cli/modules/release-update-marker" ] || {
    printf 'signed update did not replace the CLI tree\n' >&2
    exit 1
}
run rl --version >/dev/null
run "$root/scripts/install.sh" --uninstall >/dev/null
printf 'signed install/update smoke OK\n'
