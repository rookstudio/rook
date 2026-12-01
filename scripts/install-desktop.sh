#!/usr/bin/env bash
# User-level install/uninstall for the packaged Linux desktop. The bundle lives at
# `$XDG_DATA_HOME/relauncher/app`, apart from the CLI tree at `.../relauncher/cli`.
# Product data and user-installed game modules under `.../relauncher/user-modules` are never
# touched by either install or uninstall.
#
# Usage:
#   scripts/install-desktop.sh [--sha256 HEX | --no-verify] <DIRECTORY|ARCHIVE.tar.gz>
#   scripts/install-desktop.sh --uninstall
#
# A tarball beside a SHA256SUMS with its SHA256SUMS.sig is verified against the official
# release key before its digest; a lone <ARCHIVE>.sha256 is verified as before, and --sha256
# HEX pins the digest instead. --no-verify skips verification only when asked. A plain
# directory has no checksum to check.
set -euo pipefail

data="${XDG_DATA_HOME:-$HOME/.local/share}"
app="$data/relauncher/app"
desktop="$data/applications/relauncher.desktop"
icon="$data/icons/hicolor/scalable/apps/relauncher.svg"

fail() { printf 'install-desktop: %s\n' "$1" >&2; exit 1; }
running() { pgrep -f "$app/relauncher_desktop" >/dev/null 2>&1; }

uninstall=false
no_verify=false
expected_sha256=""
source=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --uninstall)
      uninstall=true
      shift
      ;;
    --sha256)
      [ "$#" -ge 2 ] || fail '--sha256 needs a hex digest'
      expected_sha256="$2"
      shift 2
      ;;
    --sha256=*)
      expected_sha256="${1#--sha256=}"
      shift
      ;;
    --no-verify)
      no_verify=true
      shift
      ;;
    -h|--help)
      sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'
      exit 0
      ;;
    -*)
      fail "unknown option $1"
      ;;
    *)
      [ -z "$source" ] || fail 'only one package may be given'
      source="$1"
      shift
      ;;
  esac
done
if [ "$no_verify" = true ] && [ -n "$expected_sha256" ]; then
  fail '--no-verify conflicts with --sha256'
fi

if [ "$uninstall" = true ]; then
  running && fail "Rook desktop is running from $app; quit it before uninstalling"
  rm -f "$desktop" "$icon"
  rm -rf "$app"
  command -v update-desktop-database >/dev/null 2>&1 && \
    update-desktop-database "$data/applications" >/dev/null 2>&1 || true
  printf 'Removed Rook desktop entry and bundle. The CLI, user game modules and data were preserved.\n'
  exit 0
fi

source="${source:-$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)}"
[ -e "$source" ] || fail "package not found: $source"

staging="$data/relauncher/.desktop-install.$$"
trap 'rm -rf "$staging"' EXIT

# The official release public key (ECDSA P-256). It verifies SHA256SUMS.sig beside an archive;
# the private half never exists in this repository. A deployment that publishes its own release
# replaces the anchor with RL_RELEASE_TRUST_KEY=<public.pem>.
official_release_public_key=$(
  cat <<'PEM'
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAESZm9nLichkPZ76x5ig4Xv6tJKxiV
6oCcZaulZn5nNyNQrMSq+cveVORg7/KEoXohGmpgmj7MGysUYPyf7ln79w==
-----END PUBLIC KEY-----
PEM
)

verify_archive() {
  wanted=$1
  command -v sha256sum >/dev/null || fail 'sha256sum (coreutils) is required to verify a checksum'
  wanted=$(printf '%s' "$wanted" | tr 'A-F' 'a-f')
  case "$wanted" in
    *[!0-9a-f]*|'') fail "invalid sha256 digest: $wanted" ;;
  esac
  [ "${#wanted}" -eq 64 ] || fail "invalid sha256 digest: $wanted"
  actual=$(sha256sum "$source" | awk '{print $1}')
  [ "$actual" = "$wanted" ] || fail "checksum mismatch for $source: expected $wanted, got $actual"
  printf 'verified sha256: %s\n' "$actual"
}

# The digest the sums file records for one archive, or nothing when it has no entry.
digest_from_sums() {
  awk -v name="$2" '
    { file = $2; sub(/^\*/, "", file); sub(/^\.\//, "", file) }
    file == name { print $1; exit }
  ' "$1"
}

# A SHA256SUMS.sig proves the sums file came from the holder of the release key; it says nothing
# about the archive until the digest it names matches the bytes on disk.
verify_sums_signature() {
  sums=$1
  command -v openssl >/dev/null || fail 'openssl is required to verify SHA256SUMS.sig'
  key="$staging/release-public.pem"
  mkdir -p "$staging"
  if [ -n "${RL_RELEASE_TRUST_KEY:-}" ]; then
    [ -f "$RL_RELEASE_TRUST_KEY" ] || \
      fail "RL_RELEASE_TRUST_KEY is not a file: $RL_RELEASE_TRUST_KEY"
    cp "$RL_RELEASE_TRUST_KEY" "$key"
  else
    printf '%s\n' "$official_release_public_key" >"$key"
  fi
  openssl dgst -sha256 -verify "$key" -signature "$sums.sig" "$sums" >/dev/null 2>&1 || \
    fail "signature verification failed for $sums.sig; the checksums are not from the official release key"
  printf 'verified release signature: %s\n' "$sums.sig"
}

if [ -d "$source" ]; then
  [ -z "$expected_sha256" ] || fail '--sha256 applies to an archive, not a directory'
  [ "$no_verify" = true ] || printf 'install-desktop: directory install has no checksum to verify\n' >&2
elif [ -f "$source" ]; then
  sums="$(dirname "$source")/SHA256SUMS"
  if [ "$no_verify" = true ]; then
    printf 'install-desktop: checksum verification skipped by --no-verify\n' >&2
  elif [ -n "$expected_sha256" ]; then
    verify_archive "$expected_sha256"
  elif [ -f "$sums" ]; then
    if [ -f "$sums.sig" ]; then
      verify_sums_signature "$sums"
    else
      printf 'install-desktop: %s is not signed; its digests are not authenticated by the release key\n' \
        "$sums" >&2
    fi
    sums_digest=$(digest_from_sums "$sums" "$(basename "$source")")
    [ -n "$sums_digest" ] || fail "SHA256SUMS has no entry for $(basename "$source")"
    verify_archive "$sums_digest"
  elif [ -f "$source.sha256" ]; then
    read -r sibling_sha256 _ <"$source.sha256" || true
    [ -n "${sibling_sha256:-}" ] || fail "checksum file is empty: $source.sha256"
    verify_archive "$sibling_sha256"
  else
    printf 'install-desktop: no checksum beside %s; the archive is unverified (pass --sha256 or --no-verify to be explicit)\n' \
      "$source" >&2
  fi
else
  fail "not a directory or archive: $source"
fi

running && fail "Rook desktop is running from $app; quit it before installing"

old="$data/relauncher/.desktop-old.$$"
mkdir -p "$staging" "$(dirname "$desktop")" "$(dirname "$icon")"

if [ -d "$source" ]; then
  cp -a "$source/." "$staging/"
else
  if tar -tzf "$source" | grep -Eq '(^/|(^|/)\.\.(/|$))'; then
    fail 'archive contains an unsafe path'
  fi
  tar -xzf "$source" -C "$staging"
  # A packaged archive stores the bundle directory at its root; accept either shape.
  if [ ! -f "$staging/VERSION" ]; then
    bundle_dirs=$(find "$staging" -mindepth 1 -maxdepth 1 -type d | wc -l)
    if [ "$bundle_dirs" -eq 1 ] && [ -f "$(find "$staging" -mindepth 2 -maxdepth 2 -name VERSION)" ]; then
      inner=$(find "$staging" -mindepth 1 -maxdepth 1 -type d)
      cp -a "$inner/." "$staging/" && rm -rf "$inner"
    fi
  fi
fi

[ -f "$staging/VERSION" ] && [ -x "$staging/run.sh" ] || \
  fail "package has no VERSION or executable run.sh: $source"
running && fail "Rook desktop started while staging; quit it before replacing $app"

# Replace by rename so a desktop process that still holds old files keeps them open.
if [ -d "$app" ]; then mv "$app" "$old" || fail "could not move the old bundle aside"; fi
if ! mv "$staging" "$app"; then
  [ -d "$old" ] && mv "$old" "$app"
  fail 'could not move the new bundle into place'
fi
rm -rf "$old"

sed \
  -e "s|^Exec=.*|Exec=$app/run.sh|" \
  -e "s|^Icon=.*|Icon=$icon|" \
  "$app/relauncher.desktop" >"$desktop"
install -m644 "$app/relauncher.svg" "$icon"
chmod +x "$app/run.sh" "$app/relauncher_desktop" "$app/relaunchd" "$app/rl"
command -v update-desktop-database >/dev/null 2>&1 && \
  update-desktop-database "$(dirname "$desktop")" >/dev/null 2>&1 || true
printf 'Installed Rook %s at %s\n' "$(cat "$app/VERSION")" "$app"
printf 'Desktop entry: %s\n' "$desktop"
