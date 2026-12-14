#!/usr/bin/env bash
# Materialize the external repositories declared in workspace.json for the CI workspace job.
# Managed sibling checkouts stay explicit in each workflow (ref: main); external pins live only in
# the manifest so a pin refresh is one change instead of one commit per repository.
set -euo pipefail

root=""
while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || { printf 'checkout-externals: --root needs a directory\n' >&2; exit 2; }
      root=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: checkout-externals.sh [--root DIR]

Fetches each workspace.json externalRepos entry at its manifest ref into its workspace path.
Existing checkouts are reused only when they already point at the pinned commit.
EOF
      exit 0
      ;;
    *)
      printf 'checkout-externals: unknown option: %s\n' "$1" >&2
      exit 2
      ;;
  esac
done

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
if [ -z "$root" ]; then
  root=$(cd "$script_dir/../.." && pwd)
fi
manifest="$root/rook/workspace/workspace.json"
[ -f "$manifest" ] || { printf 'checkout-externals: missing manifest %s\n' "$manifest" >&2; exit 1; }
command -v jq >/dev/null 2>&1 || { printf 'checkout-externals: jq is required\n' >&2; exit 1; }
command -v git >/dev/null 2>&1 || { printf 'checkout-externals: git is required\n' >&2; exit 1; }

while IFS=$'\t' read -r name rel url ref; do
  [ -n "$name" ] || continue
  if [ -z "$rel" ] || [ -z "$url" ] || [ -z "$ref" ]; then
    printf 'checkout-externals: externalRepos.%s needs path, url and ref\n' "$name" >&2
    exit 1
  fi
  dest="$root/$rel"
  if [ -d "$dest/.git" ]; then
    actual=$(git -C "$dest" rev-parse HEAD 2>/dev/null || true)
    if [ "$actual" != "$ref" ]; then
      printf 'checkout-externals: %s at %s is %s, workspace.json pins %s\n' \
        "$name" "$dest" "${actual:-unknown}" "$ref" >&2
      exit 1
    fi
    continue
  fi
  if [ -e "$dest" ]; then
    printf 'checkout-externals: %s exists at %s but is not a git checkout\n' "$name" "$dest" >&2
    exit 1
  fi
  mkdir -p "$(dirname "$dest")"
  git init -q "$dest"
  git -C "$dest" remote add origin "$url"
  if ! git -C "$dest" fetch -q --depth 1 origin "$ref"; then
    git -C "$dest" fetch -q origin "$ref"
  fi
  git -C "$dest" checkout -q --detach FETCH_HEAD
  actual=$(git -C "$dest" rev-parse HEAD)
  if [ "$actual" != "$ref" ]; then
    printf 'checkout-externals: %s checked out %s instead of pinned %s\n' \
      "$name" "$actual" "$ref" >&2
    exit 1
  fi
  printf '  external %s %s (%s)\n' "$name" "${ref:0:12}" "$rel"
done < <(jq -r '.externalRepos // {} | to_entries | sort_by(.key)[] | [.key, .value.path, .value.url, .value.ref] | @tsv' "$manifest")
