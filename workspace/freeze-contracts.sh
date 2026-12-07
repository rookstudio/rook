#!/usr/bin/env bash
# Freeze every contract lock, then (after the lock commits merge) promote the workspace manifest
# to frozen. The two phases exist because the repositories merge separately: a manifest that says
# frozen before every lock says frozen would make every pull request red.
#
# Phase 1 (flip locks):
#   freeze-contracts.sh --confirm \
#     --adr rook-core=docs/adr/0010-contract-freeze.md \
#     --adr rook=docs/adr/0001-module-contract-freeze.md
# Commit each repository's contracts.lock.json. Merge rook first, then rook-core, then the rest.
#
# Phase 2 (promote the manifest):
#   freeze-contracts.sh --promote --confirm
# This checks that every lock is frozen with an ADR, then sets contractMode=frozen. There is no
# unfreeze command; reopening a frozen surface is an incident, not a routine edit.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
confirm=false
promote=false
declare -A adrs=()
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --confirm)
      confirm=true
      shift
      ;;
    --promote)
      promote=true
      shift
      ;;
    --adr)
      [ $# -ge 2 ] || ws_fail '--adr needs REPO=PATH'
      case "$2" in
        *=*) repo=${2%%=*}; adrs[$repo]=${2#*=} ;;
        *) ws_fail '--adr must be REPO=PATH, for example rook-core=docs/adr/0010-contract-freeze.md' ;;
      esac
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: freeze-contracts.sh --root DIR --confirm --adr REPO=PATH [--adr REPO=PATH ...]
       freeze-contracts.sh --root DIR --promote --confirm

Phase 1 freezes every contract-owning repository lock; commit and merge those lock changes. Phase 2 verifies every
lock and sets contractMode=frozen in workspace.json. Both phases require --confirm.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

[ "$confirm" = true ] || ws_fail 'freeze-contracts.sh requires --confirm'

if [ "$promote" = true ]; then
  ws_step 'promoting contractMode=frozen'
  while IFS= read -r repo; do
    lock_rel=$(jq -r --arg repo "$repo" '.contracts.locks[$repo] // empty' "$workspace_manifest")
    [ -n "$lock_rel" ] || continue
    repo_path=$workspace_root/$(ws_repo_path "$repo")
    lock=$repo_path/$lock_rel
    [ -f "$lock" ] || ws_fail "$repo: missing $lock_rel; run phase 1 first"
    jq -e 'all(.contracts[]; .state == "frozen")' "$lock" >/dev/null || \
      ws_fail "$repo: not every contract is frozen; run phase 1 and merge every lock first"
    (cd "$repo_path" && bash scripts/contracts.sh verify) || \
      ws_fail "$repo: contract verification failed"
  done < <(jq -r '.contracts.locks | keys[]' "$workspace_manifest")

  tmp=$(mktemp)
  jq '.contractMode = "frozen"' "$workspace_manifest" > "$tmp"
  mv "$tmp" "$workspace_manifest"
  ws_step 'verifying the frozen workspace'
  "$(dirname "$0")/check-contracts.sh" --root "$workspace_root"
  printf '\n\033[32mCONTRACTS FROZEN\033[0m — changes now require an ADR and a version bump\n'
  exit 0
fi

while IFS= read -r repo; do
  lock_rel=$(jq -r --arg repo "$repo" '.contracts.locks[$repo] // empty' "$workspace_manifest")
  [ -n "$lock_rel" ] || continue
  adr=${adrs[$repo]:-}
  [ -n "$adr" ] || ws_fail "$repo needs --adr $repo=PATH"
  repo_path=$workspace_root/$(ws_repo_path "$repo")
  [ -f "$repo_path/$adr" ] || ws_fail "$repo: ADR does not exist: $repo_path/$adr"
  ws_step "freezing $repo"
  (cd "$repo_path" && bash scripts/contracts.sh freeze --confirm --adr "$adr")
done < <(jq -r '.contracts.locks | keys[]' "$workspace_manifest")

printf '\nLocks are frozen in the working tree. Commit each contracts.lock.json and the ADR, merge\n'
printf 'rook first, then rook-core, then the rest, and finally run:\n\n'
printf '  %s/freeze-contracts.sh --promote --confirm\n' "$(dirname "$0")"
