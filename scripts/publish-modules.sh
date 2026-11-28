#!/usr/bin/env bash
# Publish the launcher's bundled modules and separately distributable game packages.
#
# The base artifact carries only non-game modules. A module with `"kind": "game"` is published
# under $game_root as both an installable directory and a versioned tar.gz package; the base
# launcher never depends on one being present.
set -euo pipefail

cd "$(dirname "$0")/.."
publish_dir=${1:-artifacts/rl-publish}
game_root=${2:-artifacts/game-modules}
command -v jq >/dev/null || {
    printf 'publish-modules: jq is required\n' >&2
    exit 1
}

rm -rf "$publish_dir/modules" "$game_root"
mkdir -p "$publish_dir/modules" "$game_root/staging/modules"

for module_dir in modules/*/; do
    module_dir=${module_dir%/}
    manifest="$module_dir/module.json"
    [ -f "$manifest" ] || continue

    id=$(jq -r '.id // empty' "$manifest")
    version=$(jq -r '.version // "0.0.0"' "$manifest")
    kind=$(jq -r '.kind // "extension"' "$manifest")
    distribution=$(jq -r '.distribution // "bundled"' "$manifest")
    [ -n "$id" ] || {
        printf 'publish-modules: %s has no id\n' "$manifest" >&2
        exit 1
    }
    [ -n "$version" ] || version=0.0.0

    if [ "$kind" = game ] || [ "$distribution" = registry ]; then
        output="$game_root/staging/modules/$id"
    else
        output="$publish_dir/modules/$id"
    fi

    dotnet publish "$module_dir" \
        --configuration Release \
        --runtime linux-x64 \
        --self-contained false \
        -p:DebugType=None \
        -p:DebugSymbols=false \
        --output "$output" \
        --nologo || {
        printf 'publish-modules: failed to publish %s\n' "$id" >&2
        exit 1
    }
    [ -f "$output/module.json" ] || {
        printf 'publish-modules: %s is missing module.json\n' "$output" >&2
        exit 1
    }
done

# Platform contracts and native runtime libraries stay in the host. The host is a single-file
# executable, so a second copy in every module only increases download size and risks binding a
# module against a different Skia/SQLite build.
find "$publish_dir" "$game_root" -type f -name '*.pdb' -delete
find "$publish_dir" "$game_root" -type f -name '*.xml' -delete
./scripts/check-module-provenance.sh --strip "$publish_dir"
if [ -d "$game_root/staging/modules" ] && \
   find "$game_root/staging/modules" -mindepth 1 -maxdepth 1 -type d -print -quit | grep -q .; then
    ./scripts/check-module-provenance.sh --strip "$game_root/staging"
    for module in "$game_root"/staging/modules/*; do
        [ -d "$module" ] || continue
        id=$(jq -r '.id // empty' "$module/module.json")
        version=$(jq -r '.version // "0.0.0"' "$module/module.json")
        [ -n "$id" ] || continue
        rm -rf "$game_root/$id"
        mv "$module" "$game_root/$id"
        tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
            -C "$game_root" -czf "$game_root/$id-$version.tar.gz" "$id"
    done
fi
rm -rf "$game_root/staging"

printf 'publish-modules: base modules in %s; game packages in %s\n' \
    "$publish_dir/modules" "$game_root"
