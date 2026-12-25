#!/usr/bin/env bash
# Keep the view out of the backend's deps.json and include it before provenance/signing.
set -euo pipefail
module=${1%/}
output=$2
version=$3
project="$module/Desktop/${module##*/}.Desktop.csproj"
descriptor="$module/Desktop/desktop.json"
if [[ ! -f $project && ! -f $descriptor ]]; then exit 0; fi

build_options=()
if [[ -n ${ROOK_ARTIFACTS_ROOT:-} ]]; then
    build_options+=(--artifacts-path "$ROOK_ARTIFACTS_ROOT")
fi

files=$(jq -er 'select(.schemaVersion == 1 and (.dependencies | type == "array")) |
    [.assembly, .dependencies[]] | select(length == (unique | length)) |
    select(all(.[]; test("^[A-Za-z0-9_][A-Za-z0-9_.-]*\\.dll$"))) | .[]' "$descriptor")
view=$(dotnet build "$project" --configuration Release --nologo -v:q -t:Build \
    "${build_options[@]}" \
    -p:ModuleVersion="$version" -p:DebugType=None -p:DebugSymbols=false \
    -p:Deterministic=true -getProperty:TargetPath)
[[ ${view##*/} == "${files%%$'\n'*}" ]] || { echo "Desktop assembly mismatch: $project" >&2; exit 1; }
while IFS= read -r file; do
    source="${view%/*}/$file"
    if [[ -e $output/$file ]]; then
        cmp "$source" "$output/$file"
    else
        cp "$source" "$output/"
    fi
done <<< "$files"
cp "$descriptor" "$output/desktop.json"
