#!/usr/bin/env bash
# Real acceptance for the optional local-library module through the desktop's
# transport: build the module, start the real operation daemon and gRPC edge in
# an isolated profile, then run the daemon and library contract tests.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
modules_root="${ROOK_MODULES_ROOT:-$root/../rook-modules}"
library_project="$modules_root/modules/Re.Module.Library/Re.Module.Library.csproj"
stage="$(mktemp -d)"

cleanup() { rm -rf "$stage"; }
trap cleanup EXIT INT TERM

fail() { printf 'library desktop acceptance: %s\n' "$1" >&2; exit 1; }

[ -f "$library_project" ] || \
    fail "library module not found at $library_project (set ROOK_MODULES_ROOT)"
command -v dotnet >/dev/null || fail 'dotnet is required'
command -v flutter >/dev/null || fail 'flutter is required'

mkdir -p "$stage/modules/library"
printf 'Publishing the local-library module...\n'
dotnet publish "$library_project" \
    --configuration Release \
    --runtime linux-x64 \
    --self-contained false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    --output "$stage/modules/library" \
    --nologo >/dev/null
"$root/scripts/check-module-provenance.sh" --strip "$stage" >/dev/null

printf 'Starting the real daemon with the library module...\n'
RL_MODULES="$stage/modules" \
RL_LIBRARY_INTEGRATION=1 \
    "$root/scripts/check-desktop-daemon.sh"
