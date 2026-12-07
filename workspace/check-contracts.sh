#!/usr/bin/env bash
# Verify every managed repository's frozen-contract lock against the API files it names.
#
# A lock is a second, independent record of a public surface. Regenerating an approval baseline
# alone no longer passes: the lock's SHA-256 and its recorded decision must move in the same
# commit. In frozen mode the decision must name an existing ADR; the conductor never accepts a
# silent public-surface edit.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
caller=""
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --caller)
      [ $# -ge 2 ] || ws_fail '--caller needs a repository name'
      caller=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: check-contracts.sh [--root DIR] [--caller NAME]

Verifies each managed repository's lock against its approved files and decisions. It hashes the
files itself and does not run the repository's scripts/contracts.sh.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

if [ -n "$caller" ] && [ -z "$(ws_repo_path "$caller")" ]; then
  ws_fail "unknown caller repository: $caller"
fi
if command -v sha256sum >/dev/null 2>&1; then
  sha256_of() { sha256sum "$1" | awk '{print $1}'; }
elif command -v shasum >/dev/null 2>&1; then
  sha256_of() { shasum -a 256 "$1" | awk '{print $1}'; }
else
  ws_fail 'sha256sum or shasum is required'
fi
mode=$(ws_manifest '.contractMode')
[ "$mode" = stabilizing ] || [ "$mode" = frozen ] || \
  ws_fail "workspace contractMode must be 'stabilizing' or 'frozen', got '$mode'"

ws_step "contract locks ($mode)"
while IFS= read -r repo; do
  lock_rel=$(jq -r --arg repo "$repo" '.contracts.locks[$repo] // empty' "$workspace_manifest")
  [ -n "$lock_rel" ] || continue
  repo_path=$workspace_root/$(ws_repo_path "$repo")
  lock=$repo_path/$lock_rel
  if [ ! -f "$lock" ]; then
    if [ "$(ws_manifest '.ciShape')" = caller ] && { [ -z "$caller" ] || [ "$repo" != "$caller" ]; }; then
      printf '  warning: %s has no %s yet (ciShape=caller rollout)\n' "$repo" "$lock_rel" >&2
      continue
    fi
    ws_fail "$repo is missing $lock_rel"
  fi
  if ! git -C "$repo_path" ls-files --error-unmatch "$lock_rel" >/dev/null 2>&1; then
    [ "${GITHUB_ACTIONS:-false}" = true ] && ws_fail "$repo/$lock_rel is not tracked"
    printf '  warning: %s/%s is not tracked yet\n' "$repo" "$lock_rel" >&2
  fi

  jq -e '(.schemaVersion == 1) and (.contracts | type == "object") and ((.contracts | length) > 0)' \
    "$lock" >/dev/null || ws_fail "$repo/$lock_rel has an invalid shape"

  # Verify the hashes here, from the lock the conductor owns. Calling the repository's
  # contracts.sh would let a pull request weaken the verifier that judges it.
  while IFS= read -r package; do
    file=$(jq -r --arg p "$package" '.contracts[$p].file // empty' "$lock")
    expected=$(jq -r --arg p "$package" '.contracts[$p].sha256 // empty' "$lock")
    version=$(jq -r --arg p "$package" '.contracts[$p].version // 0' "$lock")
    recorded=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.version // 0' "$lock")
    reason=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.reason // empty' "$lock")
    state=$(jq -r --arg p "$package" '.contracts[$p].state // empty' "$lock")
    case "$file" in ''|/*|*..*) ws_fail "$repo: $package has an unsafe file path: '$file'" ;; esac
    [ -f "$repo_path/$file" ] || ws_fail "$repo: $package approved file is missing: $file"
    [ -n "$expected" ] || ws_fail "$repo: $package has no recorded SHA-256"
    actual=$(sha256_of "$repo_path/$file")
    [ "$actual" = "$expected" ] || ws_fail \
      "$repo: $package approved surface does not match its lock ($actual != $expected)"
    case "$version$recorded" in *[!0-9]*) ws_fail "$repo: $package version is not an integer" ;; esac
    [ "$version" -ge 1 ] || ws_fail "$repo: $package version must be at least 1"
    [ "$version" = "$recorded" ] || ws_fail \
      "$repo: $package decision version $recorded does not match version $version"
    [ -n "$reason" ] || ws_fail "$repo: $package has no recorded decision reason"
    [ "$state" = unstable ] || [ "$state" = frozen ] || \
      ws_fail "$repo: $package state must be 'unstable' or 'frozen', got '$state'"
    if [ "$mode" = frozen ]; then
      [ "$state" = frozen ] || ws_fail "$repo: $package is still '$state' in frozen mode"
      adr=$(jq -r --arg p "$package" '.contracts[$p].lastDecision.adr // empty' "$lock")
      [ -n "$adr" ] || ws_fail "$repo: $package has no ADR in frozen mode"
      case "$adr" in docs/adr/*.md) ;; *) ws_fail "$repo: $package ADR must live under docs/adr/: $adr" ;; esac
      [ -f "$repo_path/$adr" ] || ws_fail "$repo: $package names missing ADR $adr"
    fi
  done < <(jq -r '.contracts | keys[]' "$lock")

  printf '  %s: %s\n' "$repo" "$(jq -r '.contracts | keys | join(", ")' "$lock")"
done < <(jq -r '.contracts.locks | keys[]' "$workspace_manifest")

printf '\n\033[32mCONTRACTS GREEN\033[0m — every approved surface matches its recorded lock\n'
