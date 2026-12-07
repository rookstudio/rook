#!/usr/bin/env bash
# Enforce the contract-change procedure on a pull request.
#
# Stabilizing mode: a changed approved surface must change its decision record in the same pull
# request, not just its SHA. Frozen mode: additionally the change must name and include an ADR under
# docs/adr/ and raise each affected contract's version. The check is independent of the repository's
# own gate, which a pull request could otherwise weaken.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
repo_name=""
base=""
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --repo)
      [ $# -ge 2 ] || ws_fail '--repo needs a repository name'
      repo_name=$2
      shift 2
      ;;
    --base)
      [ $# -ge 2 ] || ws_fail '--base needs a commit'
      base=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: check-contract-diff.sh [--root DIR] --repo NAME --base COMMIT

Reads the contract lock for NAME and compares COMMIT..HEAD. With no base (merge queues, pushes),
the check is a no-op: the pull request run already enforced it.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

[ -n "$base" ] || {
  printf 'contract diff: no base commit (not a pull request); pull-request run enforces the policy\n'
  exit 0
}

repo_rel=$(ws_repo_path "$repo_name")
[ -n "$repo_rel" ] || ws_fail "unknown repository: $repo_name"
repo_path=$workspace_root/$repo_rel
[ -d "$repo_path/.git" ] || ws_fail "missing checkout: $repo_path"
git -C "$repo_path" cat-file -e "$base^{commit}" 2>/dev/null || ws_fail \
  "base commit $base is not available in $repo_name; fetch full history for the workspace job"

lock_rel=$(jq -r --arg repo "$repo_name" '.contracts.locks[$repo] // empty' "$workspace_manifest")
[ -n "$lock_rel" ] || {
  printf 'contract diff: %s owns no contract lock\n' "$repo_name"
  exit 0
}
lock=$repo_path/$lock_rel
[ -f "$lock" ] || ws_fail "missing lock: $lock_rel"

mode=$(ws_manifest '.contractMode')
[ "$mode" = stabilizing ] || [ "$mode" = frozen ] || ws_fail "unknown workspace contractMode '$mode'"

changed=$(git -C "$repo_path" diff --name-only "$base" HEAD --)
touched_api=false
touched_lock=false
mapfile -t api_files < <(jq -r '.contracts[].file' "$lock")
for file in "${api_files[@]}"; do
  if grep -Fxq -- "$file" <<< "$changed"; then
    touched_api=true
    break
  fi
done
grep -Fxq -- "$lock_rel" <<< "$changed" && touched_lock=true

if [ "$touched_api" != true ] && [ "$touched_lock" != true ]; then
  printf 'contract diff: no public surface or lock change in %s\n' "$repo_name"
  exit 0
fi

printf 'contract diff: %s (%s mode)\n' "$repo_name" "$mode"

if [ "$mode" = stabilizing ]; then
  [ "$touched_lock" = true ] || ws_fail \
    "$repo_name changed an approved surface without changing $lock_rel"
  while IFS= read -r package; do
    file=$(jq -r --arg p "$package" '.contracts[$p].file' "$lock")
    grep -Fxq -- "$file" <<< "$changed" || continue
    previous=$(git -C "$repo_path" show "$base:$lock_rel" 2>/dev/null \
      | jq -c --arg p "$package" '.contracts[$p].lastDecision // {}')
    current=$(jq -c --arg p "$package" '.contracts[$p].lastDecision // {}' "$lock")
    [ "$previous" != "$current" ] || ws_fail \
      "$repo_name: $package changed its surface without moving lastDecision; run scripts/contracts.sh update"
    printf '  %s: stabilizing, decision moved\n' "$package"
  done < <(jq -r '.contracts | keys[]' "$lock")
  exit 0
fi

[ "$touched_lock" = true ] || ws_fail \
  "$repo_name changed a frozen surface without changing $lock_rel"

adr_changed=$(grep -E '^docs/adr/.*\.md$' <<< "$changed" || true)
[ -n "$adr_changed" ] || ws_fail \
  "a frozen contract change requires an ADR under docs/adr/ in the same pull request"

while IFS= read -r package; do
  state=$(jq -r --arg p "$package" '.contracts[$p].state' "$lock")
  [ "$state" = frozen ] || ws_fail "$repo_name: $package is '$state' in frozen mode"
  adr=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.adr // empty' "$lock")
  [ -n "$adr" ] || ws_fail "$repo_name: $package has no ADR"
  case "$adr" in docs/adr/*.md) ;; *) ws_fail "$repo_name: $package ADR must live under docs/adr/: $adr" ;; esac
  [ -f "$repo_path/$adr" ] || ws_fail "$repo_name: $package names missing ADR $adr"

  file=$(jq -r --arg p "$package" '.contracts[$p].file' "$lock")
  if ! grep -Fxq -- "$file" <<< "$changed"; then
    printf '  %s: unchanged\n' "$package"
    continue
  fi
  grep -Fxq -- "$adr" <<< "$changed" || ws_fail \
    "$repo_name: $package decision ADR $adr is not part of this pull request"

  previous=$(git -C "$repo_path" show "$base:$lock_rel" 2>/dev/null \
    | jq -r --arg p "$package" '.contracts[$p].version // 0')
  current=$(jq -r --arg p "$package" '.contracts[$p].version // 0' "$lock")
  case "$previous$current" in *[!0-9]*) ws_fail "$repo_name: $package version is not an integer" ;; esac
  [ "$current" -gt "$previous" ] || ws_fail \
    "$repo_name: $package version did not increase ($previous -> $current) for a frozen change"
  printf '  %s: frozen, ADR %s, version %s -> %s\n' "$package" "$adr" "$previous" "$current"
done < <(jq -r '.contracts | keys[]' "$lock")

printf '\n\033[32mCONTRACT DIFF GREEN\033[0m — %s\n' "$repo_name"
