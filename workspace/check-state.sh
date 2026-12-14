#!/usr/bin/env bash
# Cross-repository state invariants for the managed repositories. This is the conductor check: it runs from the rook checkout
# against every sibling and does not trust the sibling gates to describe their own layout.
#
# It is deliberately static: no build, no network, a few seconds. CI runs it in every managed repository's
# required `workspace` job; a local run is the pre-commit/pre-push floor.
set -euo pipefail

source "$(dirname "$0")/lib.sh"
ws_require_tools

workspace_root=$workspace_default_root
ci=false
allow_dirty=false
only_repo=""
caller=""

while [ $# -gt 0 ]; do
  case "$1" in
    --root)
      [ $# -ge 2 ] || ws_fail '--root needs a directory'
      workspace_root=$(cd "$2" && pwd) || ws_fail "no such workspace root: $2"
      shift 2
      ;;
    --ci)
      ci=true
      shift
      ;;
    --allow-dirty)
      allow_dirty=true
      shift
      ;;
    --repo)
      [ $# -ge 2 ] || ws_fail '--repo needs a repository name or path'
      only_repo=$2
      shift 2
      ;;
    --caller)
      [ $# -ge 2 ] || ws_fail '--caller needs a repository name'
      caller=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: check-state.sh [--root DIR] [--ci] [--allow-dirty] [--repo NAME|PATH] [--caller NAME]

Checks every managed repository in rook/workspace/workspace.json: git identity, cleanliness, tracked
generated output, workflow pinning, CI shape, SDK alignment, host contract version and the
game-free base. With --repo, checks only that repository (used by hooks).
EOF
      exit 0
      ;;
    *)
      ws_fail "unknown option: $1"
      ;;
  esac
done

if [ "$ci" = true ] && [ "$allow_dirty" = true ]; then
  ws_fail '--ci and --allow-dirty are mutually exclusive'
fi

if [ -n "$only_repo" ]; then
  if [ -z "$(ws_repo_path "$only_repo")" ] && [ -d "$only_repo" ]; then
    only_repo=$(cd "$only_repo" && pwd)
  fi
fi

workspace_owner=$(ws_manifest '.owner')
external_names=$(jq -r '.externalRepos | keys[]' "$workspace_manifest" | tr '\n' ' ')
if [ -n "$caller" ] && [ -z "$(ws_repo_path "$caller")" ]; then
  ws_fail "unknown caller repository: $caller"
fi
tracked_generated='(^|/)(bin|obj|artifacts|build|node_modules|\.dart_tool)/'

check_remote() {
  local name=$1 url=${2:-} expected
  expected=$(ws_repo_field "$name" url)
  [ -n "$url" ] || ws_fail "$name has no origin remote; expected $expected"
  url=${url%.git}
  case "$url" in
    *github.com[:/]"$workspace_owner/$name"|"$expected"|"${expected%.git}") ;;
    *) ws_fail "$name origin is '$url', expected $workspace_owner/$name" ;;
  esac
}

check_workflows() {
  local name=$1 path=$2 wf hard bad missing
  for wf in "$path"/.github/workflows/*.yml; do
    [ -f "$wf" ] || continue
    hard=$(awk -v external="$external_names" '
      /^[[:space:]]*-?[[:space:]]*repository:/ {
        repo = $0
        sub(/^.*repository:[[:space:]]*/, "", repo)
        sub(/[[:space:]]*$/, "", repo)
        next
      }
      /^[[:space:]]+ref:[[:space:]]*[0-9a-f]{40}[[:space:]]*$/ {
        allowed = 0
        n = split(external, names, " ")
        for (i = 1; i <= n; i++) {
          if (repo ~ ("(^|/)" names[i] "$")) allowed = 1
        }
        if (!allowed) print FILENAME ":" NR ": " $0
        repo = ""
      }
    ' "$wf")
    hard_env=$(grep -nE '^[[:space:]]*[A-Z_]*_REF:[[:space:]]*[0-9a-f]{40}[[:space:]]*$' "$wf" || true)
    [ -z "$hard$hard_env" ] || ws_fail "$name pins a managed repository by commit in $wf:
$hard$hard_env
A managed sibling checkout must use 'ref: main' (or an expression); external repositories
listed in workspace.json externalRepos may be pinned."
    relib_ref=$(ws_manifest '.externalRepos.ReLib.ref // empty')
    respect_ref=$(ws_manifest '.externalRepos["Respect.CommandLine"].ref // empty')
    pin_bad=$(awk -v relib="$relib_ref" -v respect="$respect_ref" '
      /^[[:space:]]*-?[[:space:]]*repository:/ {
        repo = $0
        sub(/^.*repository:[[:space:]]*/, "", repo)
        sub(/[[:space:]]*$/, "", repo)
        next
      }
      /^[[:space:]]+ref:/ {
        ref = $0
        sub(/^.*ref:[[:space:]]*/, "", ref)
        sub(/[[:space:]]*$/, "", ref)
        expected = ""
        if (repo ~ /(^|\/)ReLib$/) expected = relib
        else if (repo ~ /(^|\/)Respect\.CommandLine$/) expected = respect
        if (expected != "" && ref !~ /^\$\{\{/ && ref != expected)
          print FILENAME ":" NR ": " repo " -> " ref " (expected " expected ")"
        repo = ""
      }
    ' "$wf")
    # A pull request cannot update every sibling's pin atomically. In caller mode the owning
    # repository must match the manifest; siblings are checked by their own pull requests. The
    # nightly train and local runs (no --caller) still enforce every repository.
    if [ -z "$caller" ] || [ "$name" = "$caller" ]; then
      [ -z "$pin_bad" ] || ws_fail "$name workflow pin disagrees with workspace.json:
$pin_bad"
    fi
    bad=$(grep -nE '^[[:space:]]+ref:[[:space:]]*[^$[:space:]]' "$wf" \
      | grep -vE 'ref:[[:space:]]*(main|refs/heads/main|[0-9a-f]{40})[[:space:]]*$' || true)
    [ -z "$bad" ] || ws_fail "$name uses a non-main, non-expression ref in $wf:
$bad"
    missing=$(awk '
      /^[[:space:]]*-?[[:space:]]*repository:/ {
        if (pending && !have) print pending
        pending = NR
        have = 0
        next
      }
      /^[[:space:]]+ref:/ { if (pending) have = 1 }
      END { if (pending && !have) print pending }
    ' "$wf")
    [ -z "$missing" ] || ws_fail "$name has a repository checkout without ref: in $wf (line $missing)"
  done
}

# The publisher entry is the source. In a pull request the two repositories cannot be updated
# atomically, so only immutable fields and the package URL shape are compared. On main/train,
# after staging, the central entry must be a full copy of the publisher entry.
check_registry_triad() {
  local central child count id version url kind min
  while IFS= read -r central; do
    id=$(jq -r '.id // empty' "$central")
    [ -n "$id" ] || ws_fail "$central: registry entry has no id"
    mapfile -t children < <(find "$workspace_root/rook-games" "$workspace_root/rook-modules" \
      -path "*/registries/*/modules/$id.json" \
      -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*/artifacts/*' 2>/dev/null)
    [ "${#children[@]}" -eq 1 ] || ws_fail \
      "$central: expected exactly one publisher entry for '$id', found ${#children[@]}"
    child=${children[0]}
    if [ -n "$caller" ]; then
      [ "$(jq -S '{id,kind,minHostApi}' "$central")" = \
        "$(jq -S '{id,kind,minHostApi}' "$child")" ] || ws_fail \
        "$central: id/kind/minHostApi differ from publisher entry $child"
      version=$(jq -r '.version // empty' "$central")
      url=$(jq -r '.package.url // empty' "$central")
      [ -n "$version" ] && [ -n "$url" ] || ws_fail "$central: version or package.url is missing"
      [ "$(basename "$url")" = "$id-$version.tar.gz" ] || ws_fail \
        "$central: package.url '$url' does not match $id-$version.tar.gz"
    else
      cmp -s <(jq -Sc . "$central") <(jq -Sc . "$child") || ws_fail \
        "$central: central entry is not a full copy of publisher entry $child (run staging or copy it)"
    fi
  done < <(find "$workspace_root/rook-registry/registries" -path '*/modules/*.json' \
    -not -path '*/bin/*' -not -path '*/obj/*' 2>/dev/null)
}

check_duplicate_copies() {
  local first repo file a b key value first_property_repo
  a="$workspace_root/rook/scripts/contracts.sh"
  b="$workspace_root/rook-core/scripts/contracts.sh"
  if [ -f "$a" ] && [ -f "$b" ] && ! cmp -s <(tr -d '\r' <"$a") <(tr -d '\r' <"$b"); then
    ws_fail "rook/scripts/contracts.sh and rook-core/scripts/contracts.sh differ; keep one copy"
  fi
  # These files are shared identity/toolchain/tooling settings in every repository that has them.
  # Directory.Build.props differs per repository for roots and comments, so only common properties
  # are compared below.
  for file in .editorconfig global.json nuget.config; do
    first=""
    while IFS= read -r repo; do
      path="$workspace_root/$(ws_repo_path "$repo")/$file"
      [ -f "$path" ] || continue
      if [ -z "$first" ]; then
        first=$path
      elif ! cmp -s <(tr -d '\r' <"$first") <(tr -d '\r' <"$path"); then
        ws_fail "$repo/$file differs from $(basename "$(dirname "$first")")/$file"
      fi
    done < <(ws_repo_names)
  done
  for key in TargetFramework Nullable ImplicitUsings LangVersion TreatWarningsAsErrors \
    AnalysisLevel EnforceCodeStyleInBuild GenerateDocumentationFile Version; do
    first=""
    first_property_repo=""
    while IFS= read -r repo; do
      path="$workspace_root/$(ws_repo_path "$repo")/Directory.Build.props"
      [ -f "$path" ] || continue
      value=$(sed -n "s:.*<$key>\([^<]*\)</$key>.*:\1:p" "$path" | head -1)
      [ -n "$value" ] || ws_fail "$repo/Directory.Build.props is missing <$key>"
      if [ -z "$first_property_repo" ]; then
        first_property_repo=$repo
        first=$value
      elif [ "$value" != "$first" ]; then
        ws_fail "$repo/Directory.Build.props <$key> is '$value', but $first_property_repo declares '$first'"
      fi
    done < <(ws_repo_names)
  done
  relib_report=$(mktemp)
  trap 'rm -f "${relib_report:-}"' EXIT
  if grep -rniE 'libs[\\/]+relib' "$workspace_root"/rook/.github/workflows \
      "$workspace_root"/rook-core/.github/workflows \
      "$workspace_root"/rook-games/.github/workflows \
      "$workspace_root"/rook-modules/.github/workflows \
      "$workspace_root"/rook-registry/.github/workflows >"$relib_report" 2>/dev/null; then
    if grep -q 'libs\\relib' "$relib_report"; then
      ws_fail "workflow uses lowercase libs\\relib; use libs/ReLib:
$(grep 'libs\\relib' "$relib_report")"
    fi
  fi
}

check_ci_shape() {
  local name=$1 path=$2 ci_file problem=""
  ci_file=$path/.github/workflows/ci.yml
  if [ ! -f "$ci_file" ]; then
    problem="has no .github/workflows/ci.yml"
  elif ! grep -q 'merge_group:' "$ci_file"; then
    problem="CI does not run on merge_group"
  elif ! grep -qE '^  gate:' "$ci_file"; then
    problem="CI has no 'gate' job"
  elif ! grep -qE '^  workspace:' "$ci_file"; then
    problem="CI has no 'workspace' job"
  elif ! grep -qE '^[[:space:]]+name:[[:space:]]*gate[[:space:]]*$' "$ci_file"; then
    problem="'gate' job has no stable display name 'gate'"
  elif ! grep -qE '^[[:space:]]+name:[[:space:]]*workspace[[:space:]]*$' "$ci_file"; then
    problem="'workspace' job has no stable display name 'workspace'"
  fi
  [ -n "$problem" ] || return 0
  ws_fail "$name $problem"
}

check_repo() {
  local name=$1 path url status generated
  path=$workspace_root/$(ws_repo_path "$name")
  [ -d "$path" ] || ws_fail "$name is missing at $path"
  [ -d "$path/.git" ] || ws_fail "$name is not a git checkout at $path"

  url=$(git -C "$path" remote get-url origin 2>/dev/null || true)
  check_remote "$name" "$url"

  if [ "$allow_dirty" != true ]; then
    status=$(git -C "$path" status --porcelain --untracked-files=normal)
    [ -z "$status" ] || ws_fail "$name is dirty; commit or stash before a green claim:
$status"
  fi

  generated=$(git -C "$path" ls-files | grep -E "$tracked_generated" || true)
  [ -z "$generated" ] || ws_fail "$name tracks generated output:
$generated"

  check_workflows "$name" "$path"
  check_ci_shape "$name" "$path"
}

repo_names=$(ws_repo_names)
if [ -n "$only_repo" ]; then
  target=""
  while IFS= read -r name; do
    path=$workspace_root/$(ws_repo_path "$name")
    [ -d "$path" ] || continue
    if [ "$only_repo" = "$name" ] || { [ -d "$only_repo" ] && [ "$(cd "$path" && pwd)" = "$only_repo" ]; }; then
      target=$name
      break
    fi
  done <<< "$repo_names"
  [ -n "$target" ] || ws_fail "repository is not in the workspace manifest: $only_repo"
  repo_names=$target
fi

ws_step "repository state"
while IFS= read -r name; do
  check_repo "$name"
  printf '  %s: clean layout, CI shape, pinned main refs\n' "$name"
done <<< "$repo_names"

if [ -n "$only_repo" ]; then
  printf '\n\033[32mWORKSPACE STATE GREEN\033[0m — %s\n' "$only_repo"
  exit 0
fi

ws_step 'toolchain alignment'
sdk=$(ws_manifest '.dotnetSdk')
while IFS= read -r name; do
  path=$workspace_root/$(ws_repo_path "$name")
  global=$path/global.json
  [ -f "$global" ] || continue
  version=$(jq -r '.sdk.version // empty' "$global")
  [ "$version" = "$sdk" ] || ws_fail "$name pins .NET SDK '$version', manifest pins '$sdk'"
  printf '  %s: SDK %s\n' "$name" "$version"
done <<< "$repo_names"

ws_step 'host contract version'
host_file=$workspace_root/$(ws_manifest '.contracts.hostVersionSource')
[ -f "$host_file" ] || ws_fail "missing host contract source: $host_file"
host_version=$(sed -n 's/.*public const int Version = \([0-9][0-9]*\);.*/\1/p' "$host_file" | head -1)
[ -n "$host_version" ] || ws_fail "cannot read ModuleContract.Version from $host_file"
manifest_host=$(ws_manifest '.contracts.hostVersion')
[ "$host_version" = "$manifest_host" ] || ws_fail \
  "ModuleContract.Version is $host_version, workspace manifest declares $manifest_host; update workspace.json deliberately"
printf '  ModuleContract.Version = %s\n' "$host_version"

contracts_csproj="$workspace_root/rook/src/Re.Module.Contracts/Re.Module.Contracts.csproj"
sdk_csproj="$workspace_root/rook/src/Re.Module.Sdk/Re.Module.Sdk.csproj"
for csproj in "$contracts_csproj" "$sdk_csproj"; do
  [ -f "$csproj" ] || ws_fail "missing SDK project: $csproj"
  asm_major=$(sed -n 's:.*<AssemblyVersion>\([0-9][0-9]*\)\..*:\1:p' "$csproj" | head -1)
  [ "$asm_major" = "$host_version" ] || ws_fail \
    "$csproj AssemblyVersion major is '${asm_major:-missing}', host contract is $host_version"
done
sdk_version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$sdk_csproj" | head -1)
[ -n "$sdk_version" ] || ws_fail "cannot read <Version> from $sdk_csproj"
file_version=$(sed -n 's:.*<FileVersion>\([^<]*\)</FileVersion>.*:\1:p' "$sdk_csproj" | head -1)
expected_file_version=$(printf '%s' "$sdk_version" | sed -E 's/^([0-9]+\.[0-9]+\.[0-9]+).*/\1.0/')
[ "$file_version" = "$expected_file_version" ] || ws_fail \
  "$sdk_csproj FileVersion is '${file_version:-missing}', expected '$expected_file_version' for Version $sdk_version"
template=$(sed -n 's/.*DefaultContractsVersion = "\([^"]*\)".*/\1/p' \
  "$workspace_root/rook/src/Re.Modules/ModuleTemplate.cs" | head -1)
[ "$template" = "$sdk_version" ] || ws_fail \
  "ModuleTemplate.DefaultContractsVersion is '${template:-missing}', SDK package Version is $sdk_version"

while IFS= read -r module; do
  min=$(jq -r '.minHostApi // 1' "$module")
  case "$min" in ''|*[!0-9]*) ws_fail "$module: minHostApi is not an integer" ;; esac
  [ "$min" -le "$host_version" ] || ws_fail \
    "$module requires minHostApi $min, host contract is $host_version"
done < <(find "$workspace_root/rook-games/games" \
  "$workspace_root/rook-modules/modules" "$workspace_root/rook/modules" \
  -name module.json -not -path '*/bin/*' -not -path '*/obj/*' \
  -not -path '*/artifacts/*' -not -path '*/samples/*' 2>/dev/null)

ws_step 'registry triad'
check_registry_triad

ws_step 'duplicate copies'
check_duplicate_copies

ws_step 'dependency direction'
core_refs=$(git -C "$workspace_root/rook-core" grep -nE 'RookRoot|(\.\./)+rook/|(\.\.\\)+rook\\' \
  -- '*.csproj' '*.props' '*.targets' 2>/dev/null || true)
[ -z "$core_refs" ] || ws_fail "rook-core references the launcher:
$core_refs"

registry_code=$(git -C "$workspace_root/rook-registry" ls-files '*.cs' '*.csproj' '*.fsproj' 2>/dev/null || true)
[ -z "$registry_code" ] || ws_fail "rook-registry carries launcher code:
$registry_code"

ws_step 'game-free base'
game_names=$(jq -r '.gameNames | join("|")' "$workspace_manifest")
[ -n "$game_names" ] || ws_fail 'workspace.json gameNames is empty'
missing_game_dirs=""
while IFS= read -r game_dir; do
  game_name=$(basename "$game_dir")
  if ! jq -e --arg name "$game_name" '.gameNames | index($name) != null' \
      "$workspace_manifest" >/dev/null; then
    missing_game_dirs+="$game_name "
  fi
done < <(find "$workspace_root/rook-games/games" -mindepth 1 -maxdepth 1 -type d 2>/dev/null | sort)
[ -z "$missing_game_dirs" ] || ws_fail \
  "workspace.json gameNames is missing rook-games/games directories: ${missing_game_dirs% }
Include shared family directories such as hoyo so the base source check covers them too."
game_offenders=$(grep -rniE "\b($game_names)\b" \
    "$workspace_root/rook/src" "$workspace_root/rook/modules" "$workspace_root/rook-core/src" \
    --include='*.cs' --include='*.json' --include='*.csproj' 2>/dev/null \
  | grep -vE '/(bin|obj)/' || true)
[ -z "$game_offenders" ] || ws_fail "base source names an official game:
$game_offenders"

ws_step 'result'
printf '  every required job is present: %s\n' "$(ws_manifest '.ci.requiredChecks | join(", ")')"
printf '\n\033[32mWORKSPACE STATE GREEN\033[0m — %s repositories\n' "$(wc -w <<< "$repo_names" | tr -d ' ')"
