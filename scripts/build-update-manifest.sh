#!/usr/bin/env bash
# Writes the signed launcher update document next to the release archive. The update command
# verifies update.json.sig with the release key, the archive digest named by the manifest, and the
# signed SHA256SUMS independently.
#
# Usage: scripts/build-update-manifest.sh VERSION [CHANNEL] [NOTES] [ARCHIVE] [DESKTOP_ARCHIVE]
# Key:   RL_UPDATE_SIGNING_KEY
#        (default ~/.config/rook-signing/update-private.pem)
#        RL_UPDATE_PREVIOUS_SIGNING_KEY optionally names the old key for a rotation release:
#        update.json.sig is then old-signed for existing clients, update.json.sig.next is
#        current-signed for launchers that already embed the replacement anchor.
# The manifest names the exact archive digest, so the release process cannot publish a manifest
# for one build beside another build's archive. The signed SHA256SUMS remains the transport check.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:?usage: build-update-manifest.sh VERSION [CHANNEL] [NOTES] [ARCHIVE]}"
channel="${2:-stable}"
notes="${3:-}"
archive="${4:-rl-linux-x64.tar.gz}"
desktop_archive="${5:-rook-desktop-linux-x64.tar.gz}"
key="${RL_UPDATE_SIGNING_KEY:-$HOME/.config/rook-signing/update-private.pem}"
previous="${RL_UPDATE_PREVIOUS_SIGNING_KEY:-}"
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
if [ -n "$previous" ] && [ ! -f "$previous" ]; then
    printf 'update manifest: previous signing key not found: %s\n' "$previous" >&2
    exit 1
fi
command -v jq >/dev/null || { printf 'update manifest: jq is required\n' >&2; exit 1; }
command -v openssl >/dev/null || { printf 'update manifest: openssl is required\n' >&2; exit 1; }

check_key() {
    label=$1
    path=$2
    curve=$(openssl pkey -in "$path" -pubout -text -noout 2>/dev/null |
        sed -n 's/.*ASN1 OID: //p' | head -1) || curve=""
    [ "$curve" = prime256v1 ] || {
        printf 'update manifest: %s key %s is not an EC P-256 private key (curve: %s)\n' \
            "$label" "$path" "${curve:-unreadable}" >&2
        exit 1
    }
}
check_key current "$key"
[ -z "$previous" ] || check_key previous "$previous"
official_update=15ead9c7e70e0d669199c78d3ef378b49cb7deb44971bfb780d889924e0443a5
current_sha=$(openssl pkey -in "$key" -pubout 2>/dev/null | sha256sum | awk '{print $1}')
if [ "$current_sha" = "$official_update" ] && [ "${GITHUB_ACTIONS:-}" != true ] \
    && [ "${RL_RELEASE_SIGNING:-}" != 1 ]; then
    printf 'update manifest: refusing the official update key outside CI; set RL_RELEASE_SIGNING=1 for an explicit manual release\n' >&2
    exit 1
fi

mkdir -p "$root/artifacts"
digest=$(sha256sum "$root/artifacts/$archive" | awk '{print $1}')
[ -n "$digest" ] || { printf 'update manifest: cannot hash %s\n' "$archive" >&2; exit 1; }
desktop_json=""
if [ -f "$root/artifacts/$desktop_archive" ]; then
    desktop_digest=$(sha256sum "$root/artifacts/$desktop_archive" | awk '{print $1}')
    [ -n "$desktop_digest" ] || {
        printf 'update manifest: cannot hash %s\n' "$desktop_archive" >&2
        exit 1
    }
    desktop_json=$(jq -n \
        --arg archive "$desktop_archive" \
        --arg sha256 "$desktop_digest" \
        '{archive: $archive, sha256: $sha256}')
fi
jq -n \
    --arg version "$version" \
    --arg channel "$channel" \
    --arg archive "$archive" \
    --arg notes "$notes" \
    --arg sha256 "$digest" \
    --arg desktop "$desktop_json" \
    '{version: $version, channel: $channel, archive: $archive, notes: $notes, sha256: $sha256}
     + (if $desktop == "" then {} else {desktop: ($desktop | fromjson)} end)' \
    >"$out"
if [ -n "$previous" ]; then
    openssl dgst -sha256 -sign "$previous" -out "$out.sig" "$out"
    openssl dgst -sha256 -sign "$key" -out "$out.sig.next" "$out"
    printf 'signed update manifest: %s (channel %s, version %s; previous + current)\n' \
        "$out" "$channel" "$version"
else
    rm -f "$out.sig.next"
    openssl dgst -sha256 -sign "$key" -out "$out.sig" "$out"
    printf 'signed update manifest: %s (channel %s, version %s)\n' "$out" "$channel" "$version"
fi
