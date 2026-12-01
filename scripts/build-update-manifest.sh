#!/usr/bin/env bash
# Writes the signed launcher update document next to the release archive. The update command
# verifies update.json.sig with the release key, then verifies the archive against the signed
# SHA256SUMS; this script never puts an archive digest in the manifest.
#
# Usage: scripts/build-update-manifest.sh VERSION [CHANNEL] [NOTES] [ARCHIVE]
# Key:   RL_UPDATE_SIGNING_KEY or RL_RELEASE_SIGNING_KEY
#        (default ~/.config/rook-signing/registry-private.pem)
# The update service verifies the detached .sig with the release key, then verifies the archive
# against the signed SHA256SUMS. The manifest never carries an archive digest of its own.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:?usage: build-update-manifest.sh VERSION [CHANNEL] [NOTES] [ARCHIVE]}"
channel="${2:-stable}"
notes="${3:-}"
archive="${4:-rl-linux-x64.tar.gz}"
key="${RL_UPDATE_SIGNING_KEY:-${RL_RELEASE_SIGNING_KEY:-$HOME/.config/rook-signing/registry-private.pem}}"
out="$root/artifacts/update.json"

case "$channel" in
    stable|beta) ;;
    *) printf 'update manifest: channel must be stable or beta\n' >&2; exit 2 ;;
esac
[ -f "$root/artifacts/$archive" ] || {
    printf 'update manifest: archive not found: %s\n' "$root/artifacts/$archive" >&2
    exit 1
}
[ -f "$key" ] || {
    printf 'update manifest: signing key not found: %s\n' "$key" >&2
    exit 1
}
command -v jq >/dev/null || { printf 'update manifest: jq is required\n' >&2; exit 1; }
command -v openssl >/dev/null || { printf 'update manifest: openssl is required\n' >&2; exit 1; }

mkdir -p "$root/artifacts"
jq -n \
    --arg version "$version" \
    --arg channel "$channel" \
    --arg archive "$archive" \
    --arg notes "$notes" \
    '{version: $version, channel: $channel, archive: $archive, notes: $notes}' \
    >"$out"
openssl dgst -sha256 -sign "$key" -out "$out.sig" "$out"
printf 'signed update manifest: %s (channel %s, version %s)\n' "$out" "$channel" "$version"
