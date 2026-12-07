#!/usr/bin/env bash
# Write SHA256SUMS for the release archives in an artifacts directory.
#
# Usage:
#   scripts/release-checksums.sh [ARTIFACTS_DIR]
#
# Only the two named release archives are listed, sorted by filename, one `<digest>  <name>`
# line each as `sha256sum` writes them. ARTIFACTS_DIR defaults to artifacts/. A published
# release signs this file with scripts/sign-release.sh; the installer verifies that signature
# before it trusts any digest written here.
set -euo pipefail

dir="${1:-artifacts}"
[ -d "$dir" ] || { printf 'release-checksums: not a directory: %s\n' "$dir" >&2; exit 1; }
command -v sha256sum >/dev/null || {
  printf 'release-checksums: sha256sum (coreutils) is required\n' >&2
  exit 1
}

archives=(rl-linux-x64.tar.gz rook-desktop-linux-x64.tar.gz)
present=()
for name in "${archives[@]}"; do
  [ -f "$dir/$name" ] && present+=("$name")
done
[ "${#present[@]}" -gt 0 ] || {
  printf 'release-checksums: no release archive in %s (looked for %s)\n' \
    "$dir" "${archives[*]}" >&2
  exit 1
}

sums="$dir/SHA256SUMS"
tmp="$dir/.SHA256SUMS.$$"
trap 'rm -f "$tmp"' EXIT
(cd "$dir" && sha256sum "${present[@]}") | sort -k2 >"$tmp"

if [ -f "$sums" ] && cmp -s "$tmp" "$sums"; then
  printf 'unchanged: %s\n' "$sums"
  exit 0
fi

mv "$tmp" "$sums"
# A signature covers the file bytes, so a changed sums file invalidates both a normal and a
# rotation signature beside it.
rm -f "$sums.sig" "$sums.sig.next"
printf 'wrote %s:\n' "$sums"
cat "$sums"
