#!/usr/bin/env bash
# The conductor's quick gate: repository state, frozen contracts, docs and friction, in seconds.
# Run it before a green claim. The full train (every managed repository gate) is train.sh and runs nightly and before a
# release, not on every edit.
#
# Scoped forms exist for the multi-agent workspace: --repo scopes one repository, --changed scopes
# every repository with local work; contracts, docs and friction remain workspace-wide. --allow-dirty
# lets a local check report the other invariants while another agent's changes are still in the
# tree. Neither is a release claim.
set -euo pipefail

dir=$(cd "$(dirname "$0")" && pwd)
root=""
full=false
changed=false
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
    --changed)
      changed=true
      shift
      ;;
    --allow-dirty|--ci)
      state_args+=("$1")
      shift
      ;;
    --help|-h)
      cat <<'EOF'
usage: verify.sh [--full] [--root DIR] [--repo NAME|PATH] [--changed] [--allow-dirty] [--ci]

Runs the state check, contract locks, docs check and friction register. --repo scopes only check-state;
--changed runs check-state for every managed repository with a local change, then the same
workspace-wide contracts, docs and friction checks. --allow-dirty keeps the state check useful while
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
  if [ ${#state_args[@]} -gt 0 ] || [ "$changed" = true ]; then
    echo "verify.sh: --full does not accept --repo/--changed/--allow-dirty/--ci" >&2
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

check_script_syntax() {
  local workspace_root manifest repo path file failed=0 shell_count=0 py_count=0 pycache
  workspace_root=${root:-$(cd "$dir/../.." && pwd)}
  manifest=$workspace_root/rook/workspace/workspace.json
  [ -f "$manifest" ] || { echo "verify.sh: no workspace manifest at $manifest" >&2; exit 2; }
  pycache=$(mktemp -d)
  while IFS= read -r repo; do
    path=$workspace_root/$(jq -r --arg name "$repo" '.repos[$name].path' "$manifest")
    [ -d "$path/.git" ] || continue
    while IFS= read -r file; do
      case "$file" in
        artifacts/*|*/artifacts/*|bin/*|*/bin/*|obj/*|*/obj/*) continue ;;
      esac
      shell_count=$((shell_count + 1))
      if ! bash -n "$path/$file"; then
        printf 'verify.sh: shell syntax check failed: %s/%s\n' "$repo" "$file" >&2
        failed=1
      fi
    done < <(git -C "$path" ls-files '*.sh')
    while IFS= read -r file; do
      case "$file" in
        artifacts/*|*/artifacts/*|bin/*|*/bin/*|obj/*|*/obj/*) continue ;;
      esac
      py_count=$((py_count + 1))
      if ! PYTHONPYCACHEPREFIX="$pycache" python3 -m py_compile "$path/$file"; then
        printf 'verify.sh: python syntax check failed: %s/%s\n' "$repo" "$file" >&2
        failed=1
      fi
    done < <(git -C "$path" ls-files '*.py')
  done < <(jq -r '.repos | keys[]' "$manifest")
  rm -rf "$pycache"
  [ "$failed" -eq 0 ] || exit 1
  printf '  script syntax OK (%s shell, %s python files)\n' "$shell_count" "$py_count"
}

check_script_syntax
python3 "$dir/sandbox-model.py"

if [ "$changed" = true ]; then
  for arg in "${state_args[@]}"; do
    if [ "$arg" != "--allow-dirty" ]; then
      echo "verify.sh: --changed does not accept --repo/--ci" >&2
      exit 2
    fi
  done
  workspace_root=${root:-$(cd "$dir/../.." && pwd)}
  manifest=$workspace_root/rook/workspace/workspace.json
  [ -f "$manifest" ] || { echo "verify.sh: no workspace manifest at $manifest" >&2; exit 2; }
  changed_repos=()
  while IFS= read -r name; do
    path=$workspace_root/$(jq -r --arg name "$name" '.repos[$name].path' "$manifest")
    [ -d "$path" ] || continue
    if [ -n "$(git -C "$path" status --porcelain --untracked-files=normal)" ]; then
      changed_repos+=("$name")
    fi
  done < <(jq -r '.repos | keys[]' "$manifest")
  if [ ${#changed_repos[@]} -eq 0 ]; then
    printf '  no managed repository has local changes\n'
  else
    for name in "${changed_repos[@]}"; do
      "$dir/check-state.sh" "${common[@]}" --repo "$name" --allow-dirty
    done
  fi
else
  "$dir/check-state.sh" "${common[@]}" "${state_args[@]}"
fi
"$dir/check-contracts.sh" "${common[@]}"
"$dir/build-lock-test.sh"
"$dir/check-unofficial-boundary.sh" "${common[@]}"
"$dir/friction/friction.py" check "${common[@]}"
"$dir/check-docs.py" "${common[@]}"
