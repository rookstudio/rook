#!/usr/bin/env bash
# Serialize one command that reads or writes the shared workspace build graph.
#
# The repositories are separate checkouts, but a project reference reaches into a sibling's
# obj/bin. Two agents running `dotnet test` in different repositories at the same time therefore
# race on the same intermediate files. This lock is workspace-scoped, not repository-scoped.
#
# Usage:
#   workspace/with-build-lock.sh dotnet test path/to/tests.csproj
#
# Gates re-exec themselves through this script, so a whole gate (including packaging) holds the
# lock and nested gates see ROOK_BUILD_LOCK_HELD and do not try to take it again. A direct
# `dotnet` call outside a gate must use this wrapper; nothing can intercept it otherwise.
set -euo pipefail

if [ $# -eq 0 ]; then
  echo "usage: with-build-lock.sh <command> [args...]" >&2
  exit 2
fi

if [ "${ROOK_BUILD_LOCK_HELD:-}" = 1 ]; then
  exec "$@"
fi

script_dir=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$script_dir/../.." && pwd)

if [ -n "${ROOK_BUILD_LOCK:-}" ]; then
  lock=$ROOK_BUILD_LOCK
elif command -v sha256sum >/dev/null 2>&1; then
  key=$(printf '%s' "$root" | sha256sum | cut -c1-16)
  lock=${TMPDIR:-/tmp}/rook-build-$key.lock
else
  key=$(printf '%s' "$root" | cksum | awk '{print $1}')
  lock=${TMPDIR:-/tmp}/rook-build-$key.lock
fi

if ! command -v flock >/dev/null 2>&1; then
  printf 'with-build-lock: flock is not installed; running without serialization\n' >&2
  exec "$@"
fi

# Take the lock in this shell and close its descriptor for the child. A long-lived compiler
# server (VBCSCompiler) must not inherit the lock and keep it after the command exits.
exec 9>"$lock"
flock -x 9
ROOK_BUILD_LOCK_HELD=1 "$@" 9>&-
