#!/usr/bin/env bash
# The conductor's quick gate: repository state and frozen contracts, in seconds. Run it before a
# green claim. The full train (every managed repository gate) is train.sh and runs nightly and before a
# release, not on every edit.
#
# Scoped forms exist for the multi-agent workspace: --repo scopes only the state check (contracts
# and friction remain workspace-wide), and --allow-dirty lets a local check report the other
# invariants while another agent's changes are still in the tree. Neither is a release claim.
set -euo pipefail

dir=$(cd "$(dirname "$0")" && pwd)
root=""
full=false
state_args=()
while [ $# -gt 0 ]; do
  case "$1" in
    --full)
      full=true
      shift
      ;;
    --root)
      [ $# -ge 2 ] || { echo "verify.sh: --root needs a directory" >&2; exit 2; }
      root=$2
      shift 2
      ;;
    --repo)
      [ $# -ge 2 ] || { echo "verify.sh: --repo needs a repository name or path" >&2; exit 2; }
      state_args+=("--repo" "$2")
      shift 2
      ;;
    --allow-dirty|--ci)
      state_args+=("$1")
      shift
      ;;
    --help|-h)
      cat <<'EOF'
usage: verify.sh [--full] [--root DIR] [--repo NAME|PATH] [--allow-dirty] [--ci]

Runs the state check, contract locks and friction register. --repo scopes only check-state;
contracts and friction stay workspace-wide. --allow-dirty keeps the state check useful while
another agent's changes are present. --full delegates to train.sh and accepts only --root.
EOF
      exit 0
      ;;
    *)
      echo "verify.sh: unknown option: $1" >&2
      exit 2
      ;;
  esac
done

if [ "$full" = true ]; then
  if [ ${#state_args[@]} -gt 0 ]; then
    echo "verify.sh: --full does not accept --repo/--allow-dirty/--ci" >&2
    exit 2
  fi
  if [ -n "$root" ]; then
    exec "$dir/train.sh" --root "$root"
  fi
  exec "$dir/train.sh"
fi

common=()
if [ -n "$root" ]; then
  common=(--root "$root")
fi

"$dir/check-state.sh" "${common[@]}" "${state_args[@]}"
"$dir/check-contracts.sh" "${common[@]}"
"$dir/friction/friction.py" check "${common[@]}"
