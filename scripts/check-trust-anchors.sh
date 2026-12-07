#!/usr/bin/env bash
# The update anchor exists in three places a release can ship: the launcher constant, the CLI
# installer and the desktop installer. A rotation that updates one but not the others produces a
# release that installs or updates only on some paths. Compare the normalized public key and its
# published fingerprint without trusting a private key.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
command -v openssl >/dev/null || { printf 'check-trust-anchors: openssl is required\n' >&2; exit 1; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

# The C# raw string is indented; the shell heredoc is not.
awk '/UpdatePublicKeyPem = """/{f=1;next} f && /^[[:space:]]*"""/{exit} f' \
    "$root/src/Re.Cli.App/OfficialTrust.cs" |
    sed 's/^[[:space:]]*//' >"$tmp/official.pem"
for script in install.sh install-desktop.sh; do
    awk '/^official_release_public_key=\$\(/{f=1;next} f && /^PEM$/{exit} f' \
        "$root/scripts/$script" |
        sed 's/^[[:space:]]*//' |
        grep -E '^(-----|[A-Za-z0-9+/=]+$)' >"$tmp/$script.pem"
done

grep -q 'BEGIN PUBLIC KEY' "$tmp/official.pem" || {
    printf 'check-trust-anchors: OfficialTrust has no update public key\n' >&2
    exit 1
}
cmp -s "$tmp/official.pem" "$tmp/install.sh.pem" || {
    printf 'check-trust-anchors: install.sh update anchor differs from OfficialTrust\n' >&2
    exit 1
}
cmp -s "$tmp/official.pem" "$tmp/install-desktop.sh.pem" || {
    printf 'check-trust-anchors: install-desktop.sh update anchor differs from OfficialTrust\n' >&2
    exit 1
}

# The published fingerprint is SHA-256 of the normalized public PEM, the same bytes the launcher
# hashes. `openssl pkey -pubout` is the normalization the release workflow uses.
fingerprint=$(openssl pkey -pubin -in "$tmp/official.pem" -pubout 2>/dev/null |
    sha256sum | awk '{print $1}') || fingerprint=""
expected=$(sed -n 's/.*PublicKeySha256 = "\([0-9a-f]\{64\}\)".*/\1/p' \
    "$root/src/Re.Cli.App/OfficialTrust.cs" | head -1)
[ -n "$fingerprint" ] && [ "$fingerprint" = "$expected" ] || {
    printf 'check-trust-anchors: update anchor fingerprint is %s, expected %s\n' \
        "${fingerprint:-unreadable}" "${expected:-missing}" >&2
    exit 1
}

printf 'trust anchors agree: %s\n' "$fingerprint"
