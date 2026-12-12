#!/usr/bin/env bash
# Regression guard for the workspace build lock. A command may leave a long-lived background
# process (VBCSCompiler is the real case); that process must not inherit the lock descriptor and
# pin the lock after the locked command exits.
set -euo pipefail

dir=$(cd "$(dirname "$0")" && pwd)
command -v flock >/dev/null 2>&1 || exit 0

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
lock=$tmp/lock

ROOK_BUILD_LOCK="$lock" "$dir/with-build-lock.sh" bash -c 'sleep 5 &' 

if ! flock -n "$lock" true; then
  echo "build-lock-test: a background descendant kept the build lock" >&2
  exit 1
fi
