#!/usr/bin/env bash
# Print the normalized official update-role public key compiled into the launcher.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source_file=$("$root/scripts/update-anchor-fingerprint.sh" --path)
[ -f "$source_file" ] || {
    printf 'update-anchor-public-key: update anchor source is missing: %s\n' "$source_file" >&2
    exit 1
}
awk '/UpdatePublicKeyPem = """/{f=1;next} f && /^[[:space:]]*"""/{exit} f' "$source_file" |
    sed 's/^[[:space:]]*//' |
    grep -E '^(-----|[A-Za-z0-9+/=]+$)' ||
    {
        printf 'update-anchor-public-key: could not read UpdatePublicKeyPem\n' >&2
        exit 1
    }
