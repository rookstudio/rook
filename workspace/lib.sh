#!/usr/bin/env bash
# Shared helpers for the workspace harness. This file is sourced, never executed directly.
# The manifest travels with the conductor checkout; every path in it is relative to the workspace
# root, not to the conductor repository.
set -euo pipefail

workspace_script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
workspace_default_root=$(cd "$workspace_script_dir/../.." && pwd)
workspace_manifest=$workspace_script_dir/workspace.json

ws_fail() {
  printf '\n\033[31mHARNESS FAILED\033[0m — %s\n' "$*" >&2
  exit 1
}

ws_step() {
  printf '\n\033[1m» %s\033[0m\n' "$*"
}

ws_manifest() {
  jq -r "$1" "$workspace_manifest"
}

ws_repo_names() {
  jq -r '.repos | keys[]' "$workspace_manifest"
}

ws_repo_path() {
  jq -r --arg repo "$1" '.repos[$repo].path // empty' "$workspace_manifest"
}

ws_repo_field() {
  jq -r --arg repo "$1" --arg field "$2" \
    '.repos[$repo][$field] // empty | if type == "array" then .[] else . end' "$workspace_manifest"
}

ws_require_tools() {
  command -v jq >/dev/null 2>&1 || ws_fail 'jq is required'
  command -v git >/dev/null 2>&1 || ws_fail 'git is required'
}
