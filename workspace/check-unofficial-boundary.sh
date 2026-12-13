#!/usr/bin/env bash
# Keep the client-patching Hytale companion outside the official game repository.
#
# The official Hytale and Deep Rock Galactic modules stay in rook-games. The Hytale
# `hytale-offline` module — which patches the client's authentication hosts and mints local
# tokens — belongs in the workspace-level rook-modules-unofficial tree. The optional DRG Mint
# provider is a separate module in the official DRG corner and is not part of the `drg` package.
set -euo pipefail
dir=$(cd "$(dirname "$0")" && pwd)
root=""
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || { printf 'unofficial-boundary: --root needs a directory\n' >&2; exit 2; }
      root=$2
      shift 2
      ;;
    *)
      printf 'unofficial-boundary: unknown argument %s\n' "$1" >&2
      exit 2
      ;;
  esac
done
root=${root:-$(cd "$dir/../.." && pwd)}

if [ -e "$root/rook-games/unofficial" ]; then
  printf 'unofficial-boundary: rook-games/unofficial must not exist; hytale-offline lives in rook-modules-unofficial\n' >&2
  exit 1
fi

printf 'unofficial-boundary: hytale-offline stays outside the official game repository\n'
