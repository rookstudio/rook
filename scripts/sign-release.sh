#!/usr/bin/env bash
# Sign an artifacts directory's SHA256SUMS with the release ECDSA P-256 private key.
#
# Usage:
#   scripts/sign-release.sh <ARTIFACTS_DIR> <ec-private-key.pem>
#
# The signature is raw DER written to SHA256SUMS.sig beside SHA256SUMS. Installers verify it
# against their embedded update anchor before trusting any digest in the sums file, so a signature
# over the same download host's checksum is what makes the archive publisher-authored.
# RL_UPDATE_SIGNING_KEY selects a separate update key; it defaults to the explicit key argument.
# The private key stays on the publisher's machine: never commit it and never copy it into the
# gate or an artifacts directory.
set -euo pipefail

dir="${1:-}"
key="${RL_UPDATE_SIGNING_KEY:-${2:-}}"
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

curve=$(openssl pkey -in "$key" -pubout -text -noout 2>/dev/null |
  sed -n 's/.*ASN1 OID: //p' | head -1) || curve=""
[ "$curve" = prime256v1 ] || {
  printf 'sign-release: %s is not an EC P-256 private key (curve: %s)\n' \
    "$key" "${curve:-unreadable}" >&2
  exit 1
}

openssl dgst -sha256 -sign "$key" -out "$sums.sig" "$sums"
printf 'Signed %s -> %s\n' "$sums" "$sums.sig"
