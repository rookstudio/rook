#!/usr/bin/env bash
# Print the update anchor fingerprint compiled into the launcher, or its source path with --path.
# The anchor source path is owned here so the release workflow and check-trust-anchors.sh cannot
# drift from a moved file.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source_file="$root/src/Re.LauncherHost/OfficialTrust.cs"
if [ "${1:-}" = "--path" ]; then
    printf '%s\n' "$source_file"
    exit 0
fi
expected=$(sed -n 's/.*PublicKeySha256 = "\([0-9a-f]\{64\}\)".*/\1/p' "$source_file" | head -1)
[ -n "$expected" ] || {
    printf 'update-anchor-fingerprint: could not read the embedded update anchor fingerprint\n' >&2
    exit 1
}
printf '%s\n' "$expected"
