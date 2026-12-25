#!/usr/bin/env bash
# Called under the workspace build lock, in a fresh generation directory.
# Usage: build-dev.sh STAGE INPUTS PREVIOUS-BUILD COMPONENT...
# Unlisted components are hard-linked from the previous immutable generation.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
rook=$(dirname "$here")
stage=${1:?expected a staging directory}
before=${2:?expected dev input manifest}
prev=$3
shift 3
build_modules=false build_host=false build_desktop=false
for component in "$@"; do
    case "$component" in
        modules) build_modules=true ;;
        host) build_host=true ;;
        desktop) build_desktop=true ;;
        *) echo "dev: unknown build component: $component" >&2; exit 2 ;;
    esac
done
fail() { echo "dev: $*" >&2; exit 1; }

export MSBUILDDISABLENODEREUSE=1
[[ $(uname -sm) == 'Linux x86_64' ]] || fail 'Linux x86-64 required'
cd "$rook"
providers="$rook/../rook-modules"
games="$rook/../rook-games"
shopt -s nullglob

reuse() {
    local component=$1
    [[ -n $prev && -d $prev/$component ]] || fail "no previous $component build to reuse"
    echo "dev: reusing $component from ${prev##*/}"
    # Admission rejects hard-linked module files, including after an interrupted swap.
    cp -a --reflink=auto -- "$prev/$component" "$stage/$component"
}

if $build_modules; then
    # Let Cargo's incremental build update the native sidecar before the provider copies it.
    "$providers/scripts/build-net.sh" --locked
    mkdir "$stage/modules"
    stage_group() {
        local repo=$1 manifest directory metadata id version output descriptor
        shift
        (($#)) || fail "no module manifests found in $repo"
        cd "$repo"
        for manifest in "$@"; do
            directory=${manifest%/*}
            metadata=$(jq -er 'select((.id | test("^[a-zA-Z0-9][a-zA-Z0-9._-]*$")) and
                (.version | test("^[a-zA-Z0-9][a-zA-Z0-9._+-]*$"))) | [.id, .version] | @tsv' "$manifest") \
                || fail "invalid module identity: $manifest"
            IFS=$'\t' read -r id version <<< "$metadata"
            if ! jq -e '(.platforms // []) | length == 0 or index("linux") != null' "$manifest" >/dev/null; then
                echo "dev: skipping $id (not for Linux)"
                continue
            fi
            output="$stage/modules/$id"
            mkdir "$output" || fail "cannot stage $id; check for duplicate module ids"
            echo "dev: publishing $id $version"
            dotnet publish "$directory" -c Release -m:1 --nologo -v:q --self-contained false \
                --runtime linux-x64 \
                -p:DebugType=None -p:DebugSymbols=false -p:ModuleVersion="$version" -o "$output"
            "$rook/scripts/package-module-view.sh" "$directory" "$output" "$version"
            cmp "$manifest" "$output/module.json"
            for descriptor in sandbox.grants.json components.json; do
                if [[ -f $directory/$descriptor ]]; then cmp "$directory/$descriptor" "$output/$descriptor"; fi
            done
        done
    }
    stage_group "$rook" "$rook"/modules/*/module.json
    stage_group "$providers" "$providers"/modules/*/module.json
    stage_group "$games" "$games"/games/*/modules/*/module.json
    cd "$rook"
    [[ -x $stage/modules/netplay/net/rook-net ]] || fail 'missing executable rook-net sidecar'
    find "$stage/modules" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
    "$rook/scripts/check-module-provenance.sh" --strip "$stage"
else
    reuse modules
fi

publish() {
    echo "dev: publishing ${1##*/}"
    dotnet publish "$rook/$1" -c Release --self-contained false --runtime linux-x64 \
        -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false \
        -p:GenerateDocumentationFile=false -m:1 --nologo -v:q -o "$stage/$2"
    find "$stage/$2" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
}
if $build_host; then
    publish src/Re.Cli.App host
else
    reuse host
fi
if $build_desktop; then
    publish apps/desktop/Rook.Desktop.App desktop
else
    reuse desktop
fi
[[ -x $stage/host/rl && -x $stage/desktop/Rook.Desktop.App ]] ||
    fail 'missing published host or desktop executable'
jq -es 'map({id,version}) | sort_by(.id) | if length > 0 and (unique_by(.id) | length) == length then . else error("invalid staged package set") end' \
    "$stage"/modules/*/module.json > "$stage/packages.json"

after=$("$here/dev-inputs.sh")
[[ $before == "$after" ]] ||
    fail 'source inputs changed during the build; rerun ./dev.sh'
jq -n --argjson inputs "$before" '{schemaVersion: 1, inputs: $inputs}' > "$stage/dev-build.json"
