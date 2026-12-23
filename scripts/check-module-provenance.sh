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

# Host-shipped implementation assemblies keep their classifier token above, but --strip removes
# them at either layout and the package gate must reject a residual copy.
host_provided() {
    case "$1" in
        BouncyCastle.Cryptography|SharpCompress|System.IO.Hashing|Re.GameKit|Re.Sharing)
            return 0
            ;;
    esac
    [ "$(classify "$1")" = platform-contract ]
}

# Host native assets can appear at the package root or under runtimes/** (for example
# runtimes/<rid>/native or runtimes/browser-wasm/nativeassets). Match by basename, case-insensitively.
host_native() {
    local name=${1,,}
    case "$name" in
        libskiasharp*|skiasharp*|libe_sqlite3*|e_sqlite3*|libavalonianative*|\
        av_libglesv2*|libharfbuzzsharp*|harfbuzzsharp*|sqlitepclraw*)
            return 0
            ;;
        *)
            return 1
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
[ "$(classify Re.GameKit)" = shared-game-library ] || {
    printf 'provenance: classifier self-check failed: Re.GameKit is not a shared game library\n' >&2
    exit 1
}
[ "$(classify Re.Sharing)" = dependency ] || {
    printf 'provenance: classifier self-check failed: Re.Sharing is not a dependency\n' >&2
    exit 1
}
for probe in BouncyCastle.Cryptography SharpCompress System.IO.Hashing Re.GameKit Re.Sharing; do
    host_provided "$probe" || {
        printf 'provenance: host-provided self-check failed: %s\n' "$probe" >&2
        exit 1
    }
done
for probe in e_sqlite3.a e_sqlite3.dll libe_sqlite3.so libSkiaSharp.dylib HarfBuzzSharp.dll \
    libHarfBuzzSharp.so libAvaloniaNative.dylib av_libglesv2.dll; do
    host_native "$probe" || {
        printf 'provenance: host-native self-check failed: %s\n' "$probe" >&2
        exit 1
    }
done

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
        # Host native assets can sit at the package root or under any runtimes/** alias, such as
        # runtimes/<rid>/native or runtimes/browser-wasm/nativeassets. Strip them recursively
        # before signing, including their Windows/macOS names.
        while IFS= read -r -d '' asset; do
            base=${asset##*/}
            if host_native "$base"; then
                rm -f -- "$asset"
                stripped=$((stripped + 1))
            fi
        done < <(find "$module" -type f -print0)
        if [ -d "$module/runtimes" ]; then
            find "$module/runtimes" -depth -type d -empty -delete
        fi
    fi
    for assembly in "$module"/*.dll; do
        [ -f "$assembly" ] || continue
        name=$(basename "$assembly")
        digest=$(sha256sum "$assembly" | cut -d' ' -f1)
        kind=$(classify "${name%.dll}")
        if [ "$strip" = true ] && host_provided "${name%.dll}"; then
            rm -f -- "$assembly"
            stripped=$((stripped + 1))
            continue
        fi
        printf '%s\t%s\t%s\n' "$name" "$digest" "$kind" >>"$entries"
        printf '%s\t%s\t%s\t%s\n' "$id" "$name" "$digest" "$kind" >>"$tmp"
    done

    if [ "$strip" = true ]; then
        for assembly in "$module"/*.dll; do
            [ -f "$assembly" ] || continue
            if host_provided "$(basename "$assembly" .dll)"; then
                printf 'provenance: --strip left host-owned assembly %s in %s\n' \
                    "$(basename "$assembly")" "$module" >&2
                exit 1
            fi
        done
        leftover=
        while IFS= read -r -d '' asset; do
            base=${asset##*/}
            if host_native "$base"; then
                leftover=$asset
                break
            fi
        done < <(find "$module" -type f -print0)
        if [ -n "$leftover" ]; then
            printf 'provenance: --strip left host native asset %s in %s\n' \
                "${leftover##*/}" "$module" >&2
            exit 1
        fi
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
