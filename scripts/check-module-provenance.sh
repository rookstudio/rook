#!/usr/bin/env bash
# Publish a provenance manifest for every module and detect divergent copies of the same
# assembly. A module package may carry its dependencies, but two modules must not carry different
# bytes under the same platform assembly name.
set -euo pipefail

cd "$(dirname "$0")/.."

strip=false
if [ "${1:-}" = "--strip" ]; then
    strip=true
    shift
fi
publish_dir=${1:-artifacts/rl-publish}
[ -d "$publish_dir/modules" ] || {
    printf 'provenance: missing module root %s/modules\n' "$publish_dir" >&2
    exit 1
}
command -v jq >/dev/null || {
    printf 'provenance: jq is required\n' >&2
    exit 1
}

export LC_ALL=C
tmp=$(mktemp)
trap 'rm -f "$tmp" "$tmp".*' EXIT
: >"$tmp"
module_count=0
stripped=0

classify() {
    case "$1" in
        # Re.Module.Contracts and Re.Module.Sdk are host-owned contracts even though their names
        # match the Re.Module.* module pattern, so they must be listed before the module branch.
        Re.Abi|Re.Accounts|Re.Application|Re.Cli|Re.Cli.UiKit|Re.Host|Re.Kernel|\
        Re.Kernel.Contracts|Re.Modules|Re.Module.Contracts|Re.Module.Sdk|\
        Re.Platform.Local|Re.Product|Re.Vocab.Core|Rook.Desktop.*|Avalonia|Avalonia.*|\
        Re.Contracts.*|Respect.*|Spectre.*|Microsoft.Extensions.*|SkiaSharp|\
        Microsoft.Data.Sqlite|SQLitePCLRaw.*)
            printf 'platform-contract'
            ;;
        Re.GameKit|Re.Steam|Re.GameFamilies.*)
            printf 'shared-game-library'
            ;;
        Re.Eco.*|ReLib*)
            printf 'game-library'
            ;;
        Re.Module.*)
            printf 'module'
            ;;
        *)
            printf 'dependency'
            ;;
    esac
}

# A host-owned assembly that slips past the classifier would be shipped inside a module, and the
# strip below would silently keep it. Pin the names that sit closest to the module branch.
for probe in Re.Module.Contracts Re.Module.Sdk; do
    [ "$(classify "$probe")" = platform-contract ] || {
        printf 'provenance: classifier self-check failed: %s is not platform-contract\n' "$probe" >&2
        exit 1
    }
done
[ "$(classify Re.Module.Accounts)" = module ] || {
    printf 'provenance: classifier self-check failed: Re.Module.Accounts is not a module\n' >&2
    exit 1
}
[ "$(classify Re.GameFamilies.Loaders)" = shared-game-library ] || {
    printf 'provenance: classifier self-check failed: Re.GameFamilies.Loaders is not a shared game library\n' >&2
    exit 1
}

for module in "$publish_dir"/modules/*; do
    [ -f "$module/module.json" ] || continue
    id=$(jq -r '.id // empty' "$module/module.json")
    [ -n "$id" ] || {
        printf 'provenance: %s/module.json has no id\n' "$module" >&2
        exit 1
    }

    entries="$tmp.$module_count"
    : >"$entries"
    if [ "$strip" = true ]; then
        # Portable publishes place native copies under runtimes/<rid>/native. Strip the
        # same host assets there before signing, including their Windows/macOS names.
        for asset in "$module"/{,runtimes/*/native/}{libSkiaSharp,libe_sqlite3,libAvaloniaNative,libHarfBuzzSharp}.{so,dylib,dll} \
                     "$module"/{,runtimes/*/native/}{e_sqlite3,HarfBuzzSharp}.dll; do
            if [ -f "$asset" ]; then
                rm -f "$asset"
                stripped=$((stripped + 1))
            fi
        done
        if compgen -G "$module/runtimes/*/native/libSkiaSharp.*" >/dev/null; then
            printf 'provenance: --strip left host Skia assets in %s\n' "$module" >&2
            exit 1
        fi
    fi
    for assembly in "$module"/*.dll; do
        [ -f "$assembly" ] || continue
        name=$(basename "$assembly")
        digest=$(sha256sum "$assembly" | cut -d' ' -f1)
        kind=$(classify "${name%.dll}")
        if [ "$strip" = true ] && [ "$kind" = platform-contract ]; then
            rm -f "$assembly"
            stripped=$((stripped + 1))
            continue
        fi
        printf '%s\t%s\t%s\n' "$name" "$digest" "$kind" >>"$entries"
        printf '%s\t%s\t%s\t%s\n' "$id" "$name" "$digest" "$kind" >>"$tmp"
    done

    if [ "$strip" = true ]; then
        for assembly in "$module"/*.dll; do
            [ -f "$assembly" ] || continue
            kind=$(classify "$(basename "$assembly" .dll)")
            if [ "$kind" = platform-contract ]; then
                printf 'provenance: --strip left host-owned assembly %s in %s\n' \
                    "$(basename "$assembly")" "$module" >&2
                exit 1
            fi
        done
    fi

    assemblies=$(jq -Rn \
        '[inputs | split("\t") | {name: .[0], sha256: .[1], kind: .[2]}]' \
        <"$entries")
    jq -n --arg moduleId "$id" --argjson assemblies "$assemblies" \
        '{schemaVersion: 1, moduleId: $moduleId, assemblies: $assemblies}' \
        >"$module/provenance.json"
    rm -f "$entries"
    module_count=$((module_count + 1))
done

[ "$module_count" -gt 0 ] || {
    printf 'provenance: no module manifests found under %s/modules\n' "$publish_dir" >&2
    exit 1
}

# One row per (module, assembly). For every assembly name used by more than one module, the
# digest must be identical; otherwise the modules disagree about the platform contract.
report=$(jq -Rn '
    [inputs | split("\t") | {module: .[0], name: .[1], digest: .[2], kind: .[3]}]
    | group_by(.name)
    | map({
        name: .[0].name,
        kind: .[0].kind,
        modules: length,
        digests: (map(.digest) | unique),
      })
    | map(select(.modules > 1))
' <"$tmp")

mismatched=$(jq -r '
    .[] | select((.digests | length) > 1)
    | select(.kind == "platform-contract" or .kind == "shared-game-library")
    | "\(.name) (\(.kind)): \(.digests | join(", "))"
' <<<"$report")
if [ -n "$mismatched" ]; then
    printf 'provenance: mismatched shared assembly copies across modules:\n%s\n' "$mismatched" >&2
    exit 1
fi

# Game libraries may legitimately be versioned per ecosystem, but the divergence must be visible.
diverging=$(jq -r '
    .[] | select((.digests | length) > 1)
    | select(.kind != "platform-contract" and .kind != "shared-game-library")
    | "\(.name) (\(.kind)): \(.digests | length) versions"
' <<<"$report")
if [ -n "$diverging" ]; then
    printf 'provenance: warning: per-ecosystem assembly versions differ:\n%s\n' "$diverging" >&2
fi

duplicates=$(jq -r '[
    .[] | select(.kind == "platform-contract" or .kind == "shared-game-library")
] | length' <<<"$report")
printf 'provenance: wrote %s manifests; stripped %s shared copies; %s duplicated shared names, all shared digests agree\n' \
    "$module_count" "$stripped" "$duplicates"
