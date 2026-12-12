#!/usr/bin/env bash
# Build every managed repository downstream of the changed one against the changed checkout.
#
# This is the cross-repository compile barrier: a launcher PR is built against the current games
# and modules main, and a contracts PR is built against the launcher, games and modules. Tests stay
# in each repository's own gate; this step catches the skew a stale sibling pin used to hide.
set -euo pipefail

# The consumer builds write into shared sibling obj/bin just like a repository gate. Hold the same
# workspace lock so a local consumer build cannot race an agent's test run.
if [ -z "${ROOK_BUILD_LOCK_HELD:-}" ] && [ -x "$(dirname "$0")/with-build-lock.sh" ]; then
  exec "$(dirname "$0")/with-build-lock.sh" "$0" "$@"
fi

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
changed=""
dry_run=false
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --changed)
      [ $# -ge 2 ] || ws_fail '--changed needs a repository name'
      changed=$2
      shift 2
      ;;
    --dry-run)
      dry_run=true
      shift
      ;;
    --help|-h)
      cat <<'EOF'
usage: build-consumers.sh [--root DIR] --changed NAME [--dry-run]

Builds the transitive consumers of NAME (from workspace.json dependsOn) in discovery order.
Requires dotnet and the sibling checkouts.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

[ -n "$changed" ] || ws_fail '--changed is required'
[ -n "$(ws_repo_path "$changed")" ] || ws_fail "unknown repository: $changed"

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export MSBUILDDISABLENODEREUSE=1
export RookRoot=$workspace_root/rook
export CoreRoot=$workspace_root/rook-core
export RespectRoot=$workspace_root/Respect.CommandLine
export ReLibRoot=$workspace_root/libs/ReLib
export ReLibMetaSourcesRoot=$workspace_root/libs/ReLib
export ReLibModsRoot=$workspace_root/libs/ReLib
export ReLibModrinthRoot=$workspace_root/libs/ReLib
export ReLibModsImportRoot=$workspace_root/libs/ReLib
export ReLibAuthElyByRoot=$workspace_root/libs/ReLib
export ReLibAuthMicrosoftRoot=$workspace_root/libs/ReLib

readarray -t all_repos < <(ws_repo_names)
declare -A seen=()
order=()
frontier=("$changed")
while [ "${#frontier[@]}" -gt 0 ]; do
  next_frontier=()
  for candidate in "${all_repos[@]}"; do
    [ "$candidate" = "$changed" ] && continue
    [ "${seen[$candidate]:-}" = 1 ] && continue
    deps=$(ws_repo_field "$candidate" dependsOn)
    for upstream in "${frontier[@]}"; do
      if grep -Fxq -- "$upstream" <<< "$deps"; then
        seen[$candidate]=1
        order+=("$candidate")
        next_frontier+=("$candidate")
        break
      fi
    done
  done
  frontier=("${next_frontier[@]}")
done

if [ "${#order[@]}" -eq 0 ]; then
  printf 'consumers: no repository depends on %s; nothing to build\n' "$changed"
  exit 0
fi

ws_step "consumers of $changed"
for repo in "${order[@]}"; do
  solution=$(ws_repo_field "$repo" solution)
  if [ -z "$solution" ]; then
    printf '  %s: no .NET solution; skipped\n' "$repo"
    continue
  fi
  repo_path=$workspace_root/$(ws_repo_path "$repo")
  [ -f "$repo_path/$solution" ] || ws_fail "$repo is missing $solution"
  if [ "$dry_run" = true ]; then
    printf '\n  would build %s (%s) against %s\n' "$repo" "$solution" "$changed"
  else
    command -v dotnet >/dev/null 2>&1 || ws_fail 'dotnet is required'
    printf '\n  building %s (%s) against %s\n' "$repo" "$solution" "$changed"
  fi
  [ "$dry_run" = true ] && continue
  (
    cd "$repo_path"
    dotnet build "$solution" --configuration Release --nologo -warnaserror
  ) || ws_fail "consumer build failed: $repo"
done

if [ "$dry_run" = true ]; then
  printf '\n\033[32mCONSUMERS GREEN\033[0m — %s would build against %s\n' "${#order[@]}" "$changed"
else
  printf '\n\033[32mCONSUMERS GREEN\033[0m — %s built against %s\n' "${#order[@]}" "$changed"
fi
