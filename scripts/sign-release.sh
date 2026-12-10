#!/usr/bin/env bash
# Sign an artifacts directory's SHA256SUMS with the release ECDSA P-256 private key.
#
# Usage:
#   scripts/sign-release.sh <ARTIFACTS_DIR> [ec-private-key.pem]
#
# The primary signature is raw DER written to SHA256SUMS.sig beside SHA256SUMS. Installers verify
# it against their embedded update anchor before trusting any digest in the sums file, so a
# signature over the same download host's checksum is what makes the archive publisher-authored.
# RL_UPDATE_SIGNING_KEY selects a separate update key; it defaults to the explicit key argument.
#
# A rotation release sets RL_UPDATE_PREVIOUS_SIGNING_KEY to the old key. The primary SHA256SUMS.sig
# is then signed by the old key (so existing clients accept it) and SHA256SUMS.sig.next is signed by
# the current key (so launchers that already embed the replacement anchor accept the same bytes).
# Without that variable the current key signs SHA256SUMS.sig and any stale .sig.next is removed.
#
# The private key stays on the publisher's machine: never commit it and never copy it into the gate
# or an artifacts directory.
set -euo pipefail

dir="${1:-}"
key="${RL_UPDATE_SIGNING_KEY:-${2:-}}"
previous="${RL_UPDATE_PREVIOUS_SIGNING_KEY:-}"
[ -n "$dir" ] && [ -n "$key" ] || {
  printf 'Usage: %s <artifacts-dir> <ec-private-key.pem>\n' "$0" >&2
  exit 1
}
sums="$dir/SHA256SUMS"
[ -f "$sums" ] || {
  printf 'sign-release: %s is missing; run scripts/release-checksums.sh %s first\n' \
    "$sums" "$dir" >&2
  exit 1
}
[ -f "$key" ] || { printf 'sign-release: key not found: %s\n' "$key" >&2; exit 1; }
command -v openssl >/dev/null || { printf 'sign-release: openssl is required\n' >&2; exit 1; }

check_key() {
  label=$1
  path=$2
  curve=$(openssl pkey -in "$path" -pubout -text -noout 2>/dev/null |
    sed -n 's/.*ASN1 OID: //p' | head -1) || curve=""
  [ "$curve" = prime256v1 ] || {
    printf 'sign-release: %s key %s is not an EC P-256 private key (curve: %s)\n' \
      "$label" "$path" "${curve:-unreadable}" >&2
    exit 1
  }
}

check_key current "$key"
# An official key is release-environment material. Refuse it from a developer shell unless the
# operator explicitly acknowledges a manual release. A generated drill key is not affected.
official_update=15ead9c7e70e0d669199c78d3ef378b49cb7deb44971bfb780d889924e0443a5
current_sha=$(openssl pkey -in "$key" -pubout 2>/dev/null | sha256sum | awk '{print $1}')
if [ "$current_sha" = "$official_update" ] && [ "${GITHUB_ACTIONS:-}" != true ] \
    && [ "${RL_RELEASE_SIGNING:-}" != 1 ]; then
  printf 'sign-release: refusing the official update key outside CI; set RL_RELEASE_SIGNING=1 for an explicit manual release\n' >&2
  exit 1
fi
if [ -n "$previous" ]; then
  [ -f "$previous" ] || {
    printf 'sign-release: previous key not found: %s\n' "$previous" >&2
    exit 1
  }
  check_key previous "$previous"
  openssl dgst -sha256 -sign "$previous" -out "$sums.sig" "$sums"
  openssl dgst -sha256 -sign "$key" -out "$sums.sig.next" "$sums"
  printf 'Signed %s -> %s (previous) and %s.next (current)\n' \
    "$sums" "$sums.sig" "$sums.sig"
  exit 0
fi

rm -f "$sums.sig.next"
openssl dgst -sha256 -sign "$key" -out "$sums.sig" "$sums"
printf 'Signed %s -> %s\n' "$sums" "$sums.sig"
