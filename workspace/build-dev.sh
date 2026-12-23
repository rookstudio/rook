#!/usr/bin/env bash
# Called under the workspace build lock, in a fresh generation directory.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
rook=$(dirname "$here")
stage=${1:?expected a staging directory}
export MSBUILDDISABLENODEREUSE=1
[[ $(uname -sm) == 'Linux x86_64' ]] || { echo 'dev: Linux x86-64 required' >&2; exit 1; }
cd "$rook"
providers="$rook/../rook-modules"
games="$rook/../rook-games"
fail() { echo "dev: $*" >&2; exit 1; }

# Let Cargo's incremental build update the native sidecar before the provider copies it.
"$providers/scripts/build-net.sh" --locked
mkdir "$stage/modules"
shopt -s nullglob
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

publish() {
    echo "dev: publishing ${1##*/}"
    dotnet publish "$rook/$1" -c Release --self-contained false --runtime linux-x64 \
        -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false \
        -p:GenerateDocumentationFile=false -m:1 --nologo -v:q -o "$stage/$2"
    find "$stage/$2" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
}
publish src/Re.Cli.App host
publish apps/desktop/Rook.Desktop.App desktop
[[ -x $stage/host/rl && -x $stage/desktop/Rook.Desktop.App ]]
jq -es 'map({id,version}) | sort_by(.id) | if length > 0 and (unique_by(.id) | length) == length then . else error("invalid staged package set") end' \
    "$stage"/modules/*/module.json > "$stage/packages.json"
