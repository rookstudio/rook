#!/usr/bin/env bash
# Build launcher-owned registry modules (distribution: registry) into deterministic signed
# archives under artifacts/modules/. The launcher base bundle is published separately by
# publish-modules.sh; this script never packages a bundled module or the developer module.
#
# Usage: scripts/package-module.sh [--portable] [--rid RID] [module-id ...]
#
# No module ids packages every launcher-owned registry module. The project list, versions and
# registry entries are read from modules/*/module.json and the sibling rook-registry checkout,
# so adding a launcher-owned registry module does not require editing this script.
set -euo pipefail
cd "$(dirname "$0")/.."

root=$(pwd)
rid=${RID:-linux-x64}
portable=false
if [ "${RL_MODULE_PORTABLE:-0}" = 1 ]; then
  portable=true
fi
registry_root=${RookRegistryRoot:-$root/../rook-registry}
requested=()
while [ $# -gt 0 ]; do
  case "$1" in
    --portable)
      portable=true
      shift
      ;;
    --rid)
      [ $# -ge 2 ] || { printf 'package-module: --rid needs a value\n' >&2; exit 2; }
      rid=$2
      shift 2
      ;;
    --rid=*)
      rid=${1#*=}
      shift
      ;;
    --*)
      printf 'package-module: unknown option %s\n' "$1" >&2
      exit 2
      ;;
    *)
      requested+=("$1")
      shift
      ;;
  esac
done
[ -n "$rid" ] || { printf 'package-module: RID cannot be empty\n' >&2; exit 2; }
for tool in jq openssl tar dotnet; do
  command -v "$tool" >/dev/null || {
    printf 'package-module: %s is required\n' "$tool" >&2
    exit 1
  }
done
[ -x "$root/scripts/check-module-provenance.sh" ] || {
  printf 'package-module: provenance helper is missing under %s/scripts\n' "$root" >&2
  exit 1
}
[ -f "$registry_root/scripts/build-registry.py" ] || {
  printf 'package-module: sibling registry checkout not found at %s\n' "$registry_root" >&2
  exit 1
}

out=artifacts/modules
stage="$root/artifacts/modules/publish"
rm -rf "$out" "$stage"
mkdir -p "$stage/modules"

module_ids=()
module_projects=()
module_versions=()
module_registries=()
module_entries=()

index_of() {
  local wanted=$1 i
  for i in "${!module_ids[@]}"; do
    if [ "${module_ids[$i]}" = "$wanted" ]; then
      printf '%s\n' "$i"
      return 0
    fi
  done
  return 1
}

for project in modules/*/Re.Module.*.csproj; do
  [ -f "$project" ] || continue
  module_dir=$(dirname "$project")
  manifest="$module_dir/module.json"
  [ -f "$manifest" ] || {
    printf 'package-module: %s has no module.json\n' "$project" >&2
    exit 1
  }
  id=$(jq -r '.id // empty' "$manifest")
  version=$(jq -r '.version // empty' "$manifest")
  distribution=$(jq -r '.distribution // "bundled"' "$manifest")
  [ -n "$id" ] || { printf 'package-module: %s has no id\n' "$manifest" >&2; exit 1; }
  [ -n "$version" ] || { printf 'package-module: %s has no version\n' "$manifest" >&2; exit 1; }
  if [ "$distribution" != registry ] || [ "$id" = dev ]; then
    continue
  fi

  entry=
  for candidate in "$registry_root"/registries/*/modules/"$id".json; do
    [ -f "$candidate" ] || continue
    [ -z "$entry" ] || {
      printf 'package-module: %s has more than one registry entry (%s, %s)\n' \
        "$id" "$entry" "$candidate" >&2
      exit 1
    }
    entry=$candidate
  done
  [ -n "$entry" ] || {
    printf 'package-module: %s has no registry entry under %s/registries/*/modules\n' \
      "$id" "$registry_root" >&2
    exit 1
  }
  registry=${entry#"$registry_root"/registries/}
  registry=${registry%%/*}
  source="$registry_root/registries/$registry/source.json"
  [ -f "$source" ] || {
    printf 'package-module: %s has no registry source at %s\n' "$id" "$source" >&2
    exit 1
  }
  if [ "$(jq -r '.enabled != false' "$source")" != true ] \
      || [ "$(jq -r '.developerOnly == true' "$source")" = true ] \
      || [ "$(jq -r '.channel // empty' "$source")" = developer ]; then
    printf 'package-module: %s belongs to a disabled or developer-only registry (%s)\n' \
      "$id" "$source" >&2
    exit 1
  fi

  module_ids+=("$id")
  module_projects+=("$project")
  module_versions+=("$version")
  module_registries+=("$registry")
  module_entries+=("$entry")
done
[ ${#module_ids[@]} -gt 0 ] || {
  printf 'package-module: no launcher-owned registry modules found under modules/\n' >&2
  exit 1
}

ids=()
if [ ${#requested[@]} -eq 0 ]; then
  ids=("${module_ids[@]}")
else
  for id in "${requested[@]}"; do
    index_of "$id" >/dev/null || {
      printf 'package-module: unknown registry module id %s (known: %s)\n' \
        "$id" "$(printf '%s ' "${module_ids[@]}")" >&2
      exit 1
    }
    ids+=("$id")
  done
fi

unique=()
for id in "${ids[@]}"; do
  duplicate=false
  for seen in "${unique[@]}"; do
    [ "$seen" = "$id" ] && duplicate=true
  done
  [ "$duplicate" = true ] || unique+=("$id")
done
ids=()
while IFS= read -r id; do
  ids+=("$id")
done < <(printf '%s\n' "${unique[@]}" | sort)

assert_registry_entry() {
  local id=$1 version=$2 i entry entry_version entry_url
  i=$(index_of "$id") || {
    printf 'package-module: unknown module id %s\n' "$id" >&2
    exit 1
  }
  entry=${module_entries[$i]}
  entry_version=$(jq -r '.version // empty' "$entry")
  entry_url=$(jq -r '.package.url // empty' "$entry")
  [ "$entry_version" = "$version" ] || {
    printf 'package-module: registry %s declares version %s but module.json is %s\n' \
      "$entry" "$entry_version" "$version" >&2
    exit 1
  }
  case "$entry_url" in
    *"$id-$version.tar.gz") ;;
    *)
      printf 'package-module: registry %s package url %s does not point at %s\n' \
        "$entry" "$entry_url" "$id-$version.tar.gz" >&2
      exit 1
      ;;
  esac
}

for id in "${ids[@]}"; do
  i=$(index_of "$id")
  version=${module_versions[$i]}
  project=${module_projects[$i]}
  assert_registry_entry "$id" "$version"
  publish_args=(
    --configuration Release
    --self-contained false
    -p:DebugType=None
    -p:DebugSymbols=false
    -p:ModuleVersion="$version"
    --output "$stage/modules/$id"
    --nologo
  )
  if [ "$portable" = false ]; then
    publish_args+=(--runtime "$rid")
  fi
  dotnet publish "$project" "${publish_args[@]}"
  "$root/scripts/package-module-view.sh" "$(dirname "$project")" "$stage/modules/$id" "$version"
  find "$stage/modules/$id" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
done

"$root/scripts/check-module-provenance.sh" --strip "$stage"
if [ "${RL_REQUIRE_SIGNED_MODULES:-0}" = 1 ] && [ -z "${RL_MODULE_SIGNING_KEY:-}" ]; then
  printf 'package-module: RL_REQUIRE_SIGNED_MODULES=1 but RL_MODULE_SIGNING_KEY is not set\n' >&2
  printf 'package-module: refusing to produce an installable release archive unsigned\n' >&2
  exit 1
fi
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
  for id in "${ids[@]}"; do
    "$root/scripts/sign-module.sh" "$stage/modules/$id" "$RL_MODULE_SIGNING_KEY"
  done
else
  printf 'package-module: modules are unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' >&2
fi

for id in "${ids[@]}"; do
  i=$(index_of "$id")
  version=${module_versions[$i]}
  archive="$out/$id-$version.tar.gz"
  tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
    -C "$stage/modules" -czf "$archive" "$id"
  [ -s "$archive" ] || {
    printf 'package-module: archive %s is empty\n' "$archive" >&2
    exit 1
  }
done
rm -rf "$stage"

printf 'packages: %s\n' "$out"
