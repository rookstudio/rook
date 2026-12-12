#!/usr/bin/env bash
# Publish the launcher's base modules into the release tree. Game and optional provider modules
# live in their own repositories and are published as separate registry packages; the base archive
# must remain game-free.
set -euo pipefail
cd "$(dirname "$0")/.."

publish_dir=artifacts/rl-publish
rid=${RID:-linux-x64}
portable=false
if [ "${RL_MODULE_PORTABLE:-0}" = 1 ]; then
    portable=true
fi
while [ $# -gt 0 ]; do
    case "$1" in
        --portable)
            portable=true
            shift
            ;;
        --rid)
            [ $# -ge 2 ] || { printf 'publish-modules: --rid needs a value\n' >&2; exit 2; }
            rid=$2
            shift 2
            ;;
        --rid=*)
            rid=${1#*=}
            shift
            ;;
        --*)
            printf 'publish-modules: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            publish_dir=$1
            shift
            ;;
    esac
done
[ -n "$rid" ] || { printf 'publish-modules: RID cannot be empty\n' >&2; exit 2; }
command -v jq >/dev/null || {
    printf 'publish-modules: jq is required\n' >&2
    exit 1
}
if [ "${RL_REQUIRE_SIGNED_MODULES:-0}" = 1 ] && [ -z "${RL_MODULE_SIGNING_KEY:-}" ]; then
    printf 'publish-modules: RL_REQUIRE_SIGNED_MODULES=1 but RL_MODULE_SIGNING_KEY is not set; refusing to publish unsigned base modules\n' >&2
    exit 1
fi

rm -rf "$publish_dir/modules"
mkdir -p "$publish_dir/modules"

declare -A seen_ids=()

publish_one() {
    module_dir=${1%/}
    manifest="$module_dir/module.json"
    [ -f "$manifest" ] || return 0
    local id kind distribution version output
    id=$(jq -r '.id // empty' "$manifest")
    kind=$(jq -r '.kind // "extension"' "$manifest")
    distribution=$(jq -r '.distribution // "bundled"' "$manifest")
    version=$(jq -r '.version // empty' "$manifest")
    [ -n "$id" ] || {
        printf 'publish-modules: %s has no id\n' "$manifest" >&2
        exit 1
    }
    [ -n "$version" ] || {
        printf 'publish-modules: %s has no version\n' "$manifest" >&2
        exit 1
    }
    if [ "$kind" = game ] || [ "$distribution" = registry ]; then
        printf 'publish-modules: %s is not a base module; refusing to bundle it\n' "$id" >&2
        exit 1
    fi
    if [ -n "${seen_ids[$id]:-}" ]; then
        printf 'publish-modules: duplicate base module id %s\n' "$id" >&2
        exit 1
    fi
    seen_ids[$id]=1

    output="$publish_dir/modules/$id"
    local -a publish_args=(
        --configuration Release
        --self-contained false
        -p:DebugType=None
        -p:DebugSymbols=false
        -p:ModuleVersion="$version"
        --output "$output"
        --nologo
    )
    if [ "$portable" = false ]; then
        publish_args+=(--runtime "$rid")
    fi
    dotnet publish "$module_dir" "${publish_args[@]}" || {
        printf 'publish-modules: failed to publish %s\n' "$id" >&2
        exit 1
    }
    [ -f "$output/module.json" ] || {
        printf 'publish-modules: %s is missing module.json\n' "$id" >&2
        exit 1
    }
}

for module_dir in modules/*/; do
    publish_one "$module_dir"
done

# The launcher's built-in library lives in the sibling provider repository. It is a bundled
# module, not a registry package: the base archive must ship it, and the provider gate must not
# look for a registry entry it will never publish.
external_modules="${ROOK_MODULES_ROOT:-../rook-modules}/modules"
if [ -d "$external_modules" ]; then
    for module_dir in "$external_modules"/*/; do
        manifest="$module_dir/module.json"
        [ -f "$manifest" ] || continue
        distribution=$(jq -r '.distribution // "registry"' "$manifest")
        [ "$distribution" = bundled ] || continue
        publish_one "$module_dir"
    done
else
    printf 'publish-modules: warning: %s is absent; bundled provider modules were not published\n' \
        "$external_modules" >&2
fi

find "$publish_dir" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
./scripts/check-module-provenance.sh --strip "$publish_dir"
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
    for module_dir in "$publish_dir"/modules/*; do
        [ -f "$module_dir/module.json" ] || continue
        ./scripts/sign-module.sh "$module_dir" "$RL_MODULE_SIGNING_KEY"
    done
else
    printf 'publish-modules: base modules are unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' >&2
fi
printf 'publish-modules: base modules in %s\n' "$publish_dir/modules"
