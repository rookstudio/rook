#!/usr/bin/env bash
# The conductor's quick gate: repository state and frozen contracts, in seconds. Run it before a
# green claim. The full train (every managed repository gate) is train.sh and runs nightly and before a
# release, not on every edit.
set -euo pipefail

dir=$(cd "$(dirname "$0")" && pwd)
args=()
full=false
while [ $# -gt 0 ]; do
  case "$1" in
    --full)
      full=true
      shift
      ;;
    *)
      args+=("$1")
      shift
      ;;
  esac
done

if [ "$full" = true ]; then
  exec "$dir/train.sh" "${args[@]}"
fi

root=""
i=0
while [ $i -lt ${#args[@]} ]; do
  if [ "${args[$i]}" = --root ]; then
    i=$((i + 1))
    root=${args[$i]:-}
  fi
  i=$((i + 1))
done

"$dir/check-state.sh" "${args[@]}"
if [ -n "$root" ]; then
  "$dir/check-contracts.sh" --root "$root"
  "$dir/friction/friction.py" check --root "$root"
else
  "$dir/check-contracts.sh"
  "$dir/friction/friction.py" check
fi
