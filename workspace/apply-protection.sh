#!/usr/bin/env bash
# Apply the same ruleset to every managed repository, from one reviewable file. This is what turns a red
# `gate` or `workspace` check into a merge that GitHub refuses, including for administrators.
#
# Run it only after the workflows in the pull request that introduces this file are on main:
# required checks that no workflow reports block every pull request. `--dry-run` prints the exact
# payload without calling GitHub.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
dry_run=false
only=""
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --dry-run)
      dry_run=true
      shift
      ;;
    --repo)
      [ $# -ge 2 ] || ws_fail '--repo needs a repository name'
      only=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: apply-protection.sh [--root DIR] [--dry-run] [--repo NAME]

Creates or updates the `main-protected` ruleset in every managed repository: no deletion, no force push,
linear history, pull request required, `gate` and `workspace` required, merge queue serialized.
Requires `gh` authenticated with repository administration.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

command -v gh >/dev/null 2>&1 || ws_fail 'gh is required'
command -v jq >/dev/null 2>&1 || ws_fail 'jq is required'
gh auth status >/dev/null 2>&1 || ws_fail 'gh is not authenticated'

owner=$(ws_manifest '.owner')
ci_shape=$(ws_manifest '.ciShape')
if [ "$dry_run" != true ] && [ "$ci_shape" != all ]; then
  ws_fail 'ciShape is caller; every managed repository must carry the gate/workspace jobs and merge_group
  before branch protection is applied. Merge the rollout, set ciShape to all, then rerun.'
fi
checks=$(jq -c '.ci.requiredChecks' "$workspace_manifest")
template=$workspace_script_dir/rulesets/main.json
[ -f "$template" ] || ws_fail "missing ruleset template: $template"

payload=$(mktemp)
trap 'rm -f "$payload"' EXIT
jq --argjson checks "$checks" '
  .rules |= map(
    if .type == "required_status_checks"
    then .parameters.required_status_checks = ($checks | map({context: .}))
    else . end
  )
' "$template" > "$payload"

repos=$(ws_repo_names)
if [ -n "$only" ]; then
  [ -n "$(ws_repo_path "$only")" ] || ws_fail "unknown repository: $only"
  repos=$only
fi

for repo in $repos; do
  endpoint="repos/$owner/$repo"
  if [ "$dry_run" = true ]; then
    printf '\n== %s (dry run) ==\n' "$repo"
    jq . "$payload"
    continue
  fi

  existing=$(gh api "$endpoint/rulesets" --jq \
    '.[] | select(.name == "main-protected") | .id' 2>/dev/null || true)
  printf '\n== %s ==\n' "$repo"
  if [ -n "$existing" ]; then
    gh api --method PUT "$endpoint/rulesets/$existing" --input "$payload" >/dev/null \
      || ws_fail "$repo: ruleset update failed (repository administration required)"
    printf '  updated ruleset %s\n' "$existing"
  else
    gh api --method POST "$endpoint/rulesets" --input "$payload" >/dev/null \
      || ws_fail "$repo: ruleset creation failed (repository administration required)"
    printf '  created ruleset\n'
  fi
  gh api "$endpoint/rulesets" --jq \
    '.[] | select(.name == "main-protected") | "  enforcement=\(.enforcement) checks=\([.rules[] | select(.type == "required_status_checks") | .parameters.required_status_checks[].context] | join(","))"' \
    || ws_fail "$repo: could not read back the ruleset"
done

printf '\n\033[32mPROTECTION APPLIED\033[0m — required checks: %s\n' "$(jq -r 'join(", ")' <<< "$checks")"
