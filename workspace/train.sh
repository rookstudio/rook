#!/usr/bin/env bash
# The release train: the conductor's quick invariants, then every managed repository gate in dependency
# order against the same checkout. Nightly and before a release; a local run is long by design.
#
# A gate is the authority for its repository. This script only decides the order and fails the
# train on the first red repository, naming the repository and its commit.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
only=""
quick=true

while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --only)
      [ $# -ge 2 ] || ws_fail '--only needs a comma-separated repository list'
      only=$2
      shift 2
      ;;
    --no-quick)
      quick=false
      shift
      ;;
    --help|-h)
      cat <<'EOF'
usage: train.sh [--root DIR] [--only rook-core,rook] [--no-quick]

Runs the quick conductor checks, then: rook-core, rook (--app-only), rook-games, rook-modules,
rook-registry. ReLib is an independent library and is not gated here; games and modules build
against its checkout.
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

order=(rook-core rook rook-games rook-modules rook-registry)
if [ -n "$only" ]; then
  requested=${only//,/ }
  filtered=()
  for repo in "${order[@]}"; do
    for wanted in $requested; do
      [ "$repo" = "$wanted" ] && filtered+=("$repo")
    done
  done
  [ "${#filtered[@]}" -gt 0 ] || ws_fail "--only selected no repositories: $only"
  order=("${filtered[@]}")
fi

if [ "$quick" = true ]; then
  ws_step 'conductor checks'
  "$(dirname "$0")/verify.sh" --root "$workspace_root"
fi

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export MSBUILDDISABLENODEREUSE=1
export RookRoot=$workspace_root/rook
export CoreRoot=$workspace_root/rook-core
export ReLibRoot=$workspace_root/libs/ReLib
export ReLibMetaSourcesRoot=$workspace_root/libs/ReLib
export ReLibModsRoot=$workspace_root/libs/ReLib
export ReLibModrinthRoot=$workspace_root/libs/ReLib
export ReLibModsImportRoot=$workspace_root/libs/ReLib
export ReLibAuthElyByRoot=$workspace_root/libs/ReLib
export ReLibAuthMicrosoftRoot=$workspace_root/libs/ReLib

results='[]'
for repo in "${order[@]}"; do
  repo_path=$workspace_root/$(ws_repo_path "$repo")
  gate=$(ws_repo_field "$repo" gate)
  [ -n "$gate" ] || ws_fail "$repo has no gate in workspace.json"
  [ -f "$repo_path/$gate" ] || ws_fail "$repo gate is missing: $repo_path/$gate"
  commit=$(git -C "$repo_path" rev-parse HEAD)
  extra=()
  [ "$repo" = rook ] && extra+=('--app-only')

  ws_step "$repo gate ($commit)"
  (cd "$repo_path" && bash "$gate" "${extra[@]}") || ws_fail "$repo gate failed at $commit"
  results=$(jq --arg repo "$repo" --arg commit "$commit" --arg gate "$gate" \
    '. + [{repo: $repo, commit: $commit, gate: $gate}]' <<< "$results")
done

if [ -x "$workspace_root/rook/artifacts/rl-publish/rl" ] && \
   [ -f "$workspace_root/rook-registry/scripts/build-revocations.sh" ]; then
  ws_step 'workspace registry enrollment integration'
  (cd "$workspace_root/rook" && \
    RookRegistryRoot="$workspace_root/rook-registry" \
    bash scripts/check-registry-install.sh) || \
    ws_fail 'workspace registry enrollment integration failed'
fi

if [ -x "$workspace_root/rook/artifacts/rl-publish/rl" ] && \
   [ -d "$workspace_root/rook/artifacts/rl-publish/modules" ] && \
   [ -f "$workspace_root/rook-registry/scripts/build-registry-set.py" ] && \
   [ -f "$workspace_root/rook/samples/Re.Sample.ExternalModule/Re.Sample.ExternalModule.csproj" ]; then
  ws_step 'workspace official add-ons pipeline integration'
  (cd "$workspace_root/rook" && \
    RookRegistryRoot="$workspace_root/rook-registry" \
    bash scripts/check-official-addons.sh) || \
    ws_fail 'workspace official add-ons pipeline integration failed'
fi

out=$workspace_root/rook/artifacts/workspace
mkdir -p "$out"
jq -n --arg at "$(date -u +%Y-%m-%dT%H:%M:%SZ)" --argjson gates "$results" \
  '{schemaVersion: 1, completedAt: $at, gates: $gates}' > "$out/train.json"
printf '\n\033[32mTRAIN GREEN\033[0m — %s gates; record: %s\n' "${#order[@]}" "$out/train.json"
