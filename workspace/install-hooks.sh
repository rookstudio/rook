#!/usr/bin/env bash
# Install the workspace hooks into every managed repository of the local checkout. Hooks are a local
# guardrail; the conductor check in CI is the authority, because hooks can be skipped or unset.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
uninstall=false
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --uninstall)
      uninstall=true
      shift
      ;;
    --help|-h)
      cat <<'EOF'
usage: install-hooks.sh [--root DIR] [--uninstall]

Sets core.hooksPath in every managed repository to rook/workspace/hooks. Uninstall removes the setting,
restoring Git's default. Hooks can be bypassed with --no-verify; CI cannot.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

hooks=$workspace_script_dir/hooks
chmod +x "$hooks/pre-commit" "$hooks/pre-push" "$hooks/commit-msg"

while IFS= read -r repo; do
  path=$workspace_root/$(ws_repo_path "$repo")
  [ -d "$path/.git" ] || {
    printf '  %s: no checkout, skipped\n' "$repo"
    continue
  }
  if [ "$uninstall" = true ]; then
    git -C "$path" config --unset core.hooksPath 2>/dev/null || true
    printf '  %s: hooks uninstalled\n' "$repo"
  else
    git -C "$path" config core.hooksPath "$hooks"
    printf '  %s: %s\n' "$repo" "$hooks"
  fi
done < <(ws_repo_names)

if [ "$uninstall" = false ]; then
  printf '\nHooks installed. They refuse direct main pushes, contract drift and bad commit subjects.\n'
  printf 'CI still runs the same checks without an escape hatch.\n'
fi
