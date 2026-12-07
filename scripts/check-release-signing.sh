#!/usr/bin/env bash
# Hermetic check of the release-signing convention: a normal release signs SHA256SUMS.sig with the
# current key; a rotation release keeps an old-key SHA256SUMS.sig for existing clients and adds a
# current-key SHA256SUMS.sig.next. The sums updater must invalidate both signatures when the file
# changes. No repository artifact or real signing key is used.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
command -v openssl >/dev/null || { printf 'check-release-signing: openssl is required\n' >&2; exit 1; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/artifacts"

printf 'fixture archive\n' >"$tmp/artifacts/rl-linux-x64.tar.gz"
(cd "$tmp/artifacts" && sha256sum rl-linux-x64.tar.gz >SHA256SUMS)
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/old-key.pem"
openssl pkey -in "$tmp/old-key.pem" -pubout -out "$tmp/old-public.pem"
openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/current-key.pem"
openssl pkey -in "$tmp/current-key.pem" -pubout -out "$tmp/current-public.pem"

verify() {
    key=$1
    signature=$2
    openssl dgst -sha256 -verify "$key" -signature "$signature" \
        "$tmp/artifacts/SHA256SUMS" >/dev/null
}

# Rotation: the old key owns the primary signature; the current key owns .sig.next.
env RL_UPDATE_SIGNING_KEY="$tmp/current-key.pem" \
    RL_UPDATE_PREVIOUS_SIGNING_KEY="$tmp/old-key.pem" \
    "$root/scripts/sign-release.sh" "$tmp/artifacts" >/dev/null
[ -s "$tmp/artifacts/SHA256SUMS.sig" ] || {
    printf 'check-release-signing: rotation did not write the primary signature\n' >&2
    exit 1
}
[ -s "$tmp/artifacts/SHA256SUMS.sig.next" ] || {
    printf 'check-release-signing: rotation did not write the alternate signature\n' >&2
    exit 1
}
verify "$tmp/old-public.pem" "$tmp/artifacts/SHA256SUMS.sig"
verify "$tmp/current-public.pem" "$tmp/artifacts/SHA256SUMS.sig.next"
if verify "$tmp/current-public.pem" "$tmp/artifacts/SHA256SUMS.sig" 2>/dev/null; then
    printf 'check-release-signing: primary signature unexpectedly verified with the current key\n' >&2
    exit 1
fi

# A normal release signs the primary with the current key and removes a stale alternate.
printf 'stale\n' >"$tmp/artifacts/SHA256SUMS.sig.next"
env RL_UPDATE_SIGNING_KEY="$tmp/current-key.pem" \
    "$root/scripts/sign-release.sh" "$tmp/artifacts" >/dev/null
[ ! -e "$tmp/artifacts/SHA256SUMS.sig.next" ] || {
    printf 'check-release-signing: normal release kept a stale alternate signature\n' >&2
    exit 1
}
verify "$tmp/current-public.pem" "$tmp/artifacts/SHA256SUMS.sig"

# Changing the sums invalidates both the primary and alternate signature.
printf 'changed\n' >>"$tmp/artifacts/rl-linux-x64.tar.gz"
"$root/scripts/release-checksums.sh" "$tmp/artifacts" >/dev/null
[ ! -e "$tmp/artifacts/SHA256SUMS.sig" ] || {
    printf 'check-release-signing: changed sums kept the primary signature\n' >&2
    exit 1
}
[ ! -e "$tmp/artifacts/SHA256SUMS.sig.next" ] || {
    printf 'check-release-signing: changed sums kept the alternate signature\n' >&2
    exit 1
}

# The update manifest follows the same convention. Give the script its own root so the repository
# artifacts are not touched.
mkdir -p "$tmp/repo/scripts" "$tmp/repo/artifacts"
cp "$root/scripts/build-update-manifest.sh" "$tmp/repo/scripts/"
printf 'manifest fixture\n' >"$tmp/repo/artifacts/rl-linux-x64.tar.gz"
env RL_UPDATE_SIGNING_KEY="$tmp/current-key.pem" \
    RL_UPDATE_PREVIOUS_SIGNING_KEY="$tmp/old-key.pem" \
    "$tmp/repo/scripts/build-update-manifest.sh" 1.0.0 stable notes >/dev/null
[ -s "$tmp/repo/artifacts/update.json.sig" ] || {
    printf 'check-release-signing: rotation manifest has no primary signature\n' >&2
    exit 1
}
[ -s "$tmp/repo/artifacts/update.json.sig.next" ] || {
    printf 'check-release-signing: rotation manifest has no alternate signature\n' >&2
    exit 1
}
openssl dgst -sha256 -verify "$tmp/old-public.pem" \
    -signature "$tmp/repo/artifacts/update.json.sig" \
    "$tmp/repo/artifacts/update.json" >/dev/null
openssl dgst -sha256 -verify "$tmp/current-public.pem" \
    -signature "$tmp/repo/artifacts/update.json.sig.next" \
    "$tmp/repo/artifacts/update.json" >/dev/null

env RL_UPDATE_SIGNING_KEY="$tmp/current-key.pem" \
    "$tmp/repo/scripts/build-update-manifest.sh" 1.0.0 stable notes >/dev/null
[ ! -e "$tmp/repo/artifacts/update.json.sig.next" ] || {
    printf 'check-release-signing: normal manifest kept a stale alternate signature\n' >&2
    exit 1
}
openssl dgst -sha256 -verify "$tmp/current-public.pem" \
    -signature "$tmp/repo/artifacts/update.json.sig" \
    "$tmp/repo/artifacts/update.json" >/dev/null

printf 'release signing rotation OK\n'
