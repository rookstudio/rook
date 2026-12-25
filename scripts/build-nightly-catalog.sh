#!/usr/bin/env bash
# Build a standalone local Nightly child registry from fresh Release builds of the enabled,
# nondeveloper modules that carry sibling registry metadata.
#
# Usage:
#   scripts/build-nightly-catalog.sh OUTPUT_DIRECTORY KEY_DIRECTORY
#
# Hold the workspace build lock around this script; it never takes the lock itself:
#   ./workspace/with-build-lock.sh ./scripts/build-nightly-catalog.sh OUT KEYS
#
# KEY_DIRECTORY must contain independent local signing private keys named module.pem and
# registry.pem. OUTPUT_DIRECTORY must not exist or must be empty. The result is:
#   OUTPUT_DIRECTORY/registries/nightly/modules/<id>.json
#   OUTPUT_DIRECTORY/registries/nightly/packages/<id>-<version>.tar.gz
#   OUTPUT_DIRECTORY/registries/nightly/registry.json
#   OUTPUT_DIRECTORY/registries/nightly/source.json
#
# No private key material is copied into OUTPUT_DIRECTORY.
set -euo pipefail

usage() {
    cat <<'USAGE'
Usage: build-nightly-catalog.sh OUTPUT_DIRECTORY KEY_DIRECTORY

Build the standalone local Nightly child registry under
OUTPUT_DIRECTORY/registries/nightly from fresh Release module builds of the sibling
repositories. OUTPUT_DIRECTORY must not exist or must be empty. KEY_DIRECTORY must contain
module.pem and registry.pem local signing keys. Run under the workspace build lock.
USAGE
}

fail() { printf 'build-nightly-catalog: %s\n' "$*" >&2; exit 1; }

encoded_remap_flags() {
    local IFS=$'\x1f'
    local result= mapping
    for mapping in "$@"; do
        [[ -n $mapping ]] || continue
        result+="${result:+$IFS}--remap-path-prefix=$mapping"
    done
    printf '%s' "$result"
}

collect_private_path_args() {
    PRIVATE_PATH_ARGS=()
    local -a prefixes=("$workspace" "${out:-}" "${work:-}")
    [[ -n ${HOME:-} ]] && prefixes+=("$HOME")
    [[ -n ${CARGO_HOME:-} ]] && prefixes+=("$CARGO_HOME")
    [[ -n ${RUSTUP_HOME:-} ]] && prefixes+=("$RUSTUP_HOME")
    if [[ -n ${USER:-} ]]; then
        prefixes+=("/home/$USER" "/Users/$USER" "C:\\Users\\$USER" "C:/Users/$USER")
    fi
    local prefix
    for prefix in "${prefixes[@]}"; do
        [[ -n $prefix ]] || continue
        PRIVATE_PATH_ARGS+=(--forbid-prefix "$prefix")
    done
    if [[ -n ${mint_hook_source:-} ]]; then
        PRIVATE_PATH_ARGS+=(--allow-embedded "Re.Module.DrgMint.dll=$mint_hook_source")
    fi
}

if [[ $# -eq 1 && ( $1 == -h || $1 == --help ) ]]; then
    usage
    exit 0
fi
if [[ $# -ne 2 ]]; then
    usage >&2
    exit 2
fi

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P) || exit 1
rook_root=$(cd "$script_dir/.." && pwd -P) || exit 1
workspace=$(cd "$rook_root/.." && pwd -P) || exit 1
registry_repo=$workspace/rook-registry
modules_repo=$workspace/rook-modules
games_repo=$workspace/rook-games

[[ -d $registry_repo && -f $registry_repo/scripts/build-registry.py ]] \
    || fail 'sibling rook-registry checkout is missing'
[[ -d $modules_repo && -x $modules_repo/scripts/build-net.sh ]] \
    || fail 'sibling rook-modules checkout is missing'
[[ -d $games_repo ]] || fail 'sibling rook-games checkout is missing'
[[ -x $rook_root/scripts/package-module-view.sh \
    && -x $rook_root/scripts/check-module-provenance.sh \
    && -x $rook_root/scripts/sign-module.sh ]] \
    || fail 'launcher packaging and signing helpers are missing'
[[ -f $script_dir/build-nightly-catalog-metadata.py ]] \
    || fail 'build-nightly-catalog-metadata.py is missing'
[[ -f $script_dir/check-private-paths.py ]] \
    || fail 'check-private-paths.py is missing'

for tool in dotnet jq python3 openssl tar gzip cargo realpath; do
    command -v "$tool" >/dev/null 2>&1 || fail "$tool is required"
done
[[ $(tar --version 2>/dev/null) == *'GNU tar'* ]] || fail 'GNU tar is required'
[[ $(uname -sm) == 'Linux x86_64' ]] || fail 'a Linux x86-64 host is required'
rid=linux-x64

out_arg=$1
keys_arg=$2
[[ -n $out_arg ]] || fail 'OUTPUT_DIRECTORY must not be empty'
[[ -n $keys_arg ]] || fail 'KEY_DIRECTORY must not be empty'
out=$(realpath -m -- "$out_arg") || fail "cannot resolve output directory: $out_arg"
[[ $out != / ]] || fail 'output directory must not be /'
key_dir=$(realpath -m -- "$keys_arg") || fail "cannot resolve key directory: $keys_arg"
[[ -d $key_dir ]] || fail "key directory is missing: $key_dir"
[[ $out != "$key_dir" ]] || fail 'output directory must not be the key directory'
case "$out/" in
    "$key_dir/"*) fail 'output directory must not be inside the key directory' ;;
esac

module_key=$key_dir/module.pem
registry_key=$key_dir/registry.pem
for key in "$module_key" "$registry_key"; do
    [[ -f $key ]] || fail "missing local signing key: $key"
    openssl pkey -in "$key" -noout >/dev/null 2>&1 \
        || fail "signing key is not a readable private key: $key"
done
cd "$workspace" || fail "cannot enter workspace: $workspace"

work=
created_out=false
cleanup() {
    local status=$?
    trap - EXIT
    if [[ -n ${work:-} ]]; then
        rm -rf -- "$work" || true
    fi
    if [[ $status -ne 0 && ${created_out:-false} == true && -n ${out:-} ]]; then
        rmdir -- "$out" 2>/dev/null || true
    fi
    exit "$status"
}
trap cleanup EXIT

if [[ -e $out || -L $out ]]; then
    [[ -d $out && ! -L $out ]] \
        || fail "output path exists and is not a directory: $out"
    [[ -z $(find "$out" -mindepth 1 -maxdepth 1 -print -quit) ]] \
        || fail "output directory must be empty: $out"
else
    mkdir -p -- "$out" || fail "cannot create output directory: $out"
    created_out=true
fi

work=$out/.nightly-build
mkdir -- "$work" || fail "cannot create build directory: $work"
stage=$work/stage
registry_dir=$work/registry
plan=$work/plan.tsv
mkdir -p -- "$stage/modules" "$registry_dir/modules" "$registry_dir/packages" \
    || fail 'cannot create staging directories'

export MSBUILDDISABLENODEREUSE=1
export LC_ALL=C

path_map="$workspace=/_/workspace,$work=/_/build"
if [[ -n ${HOME:-} ]]; then
    path_map+=",$HOME=/_/home"
fi

echo 'nightly-catalog: preparing module metadata from sibling registry sources'
python3 "$script_dir/build-nightly-catalog-metadata.py" prepare \
    --workspace "$workspace" \
    --registry-repo "$registry_repo" \
    --modules-out "$registry_dir/modules" \
    --source-out "$registry_dir/source.json" \
    --plan "$plan" || fail 'metadata preparation failed'

rows=()
while IFS= read -r line; do
    if [[ -n $line ]]; then
        rows+=("$line")
    fi
done <"$plan"
(( ${#rows[@]} > 0 )) || fail 'metadata preparation produced an empty plan'

mint_hook_source=
for row in "${rows[@]}"; do
    IFS=$'\t' read -r id version module_dir project <<<"$row"
    if [[ $id != drg-mint ]]; then
        continue
    fi
    mint_hook_source=$module_dir/MintHook/x3daudio1_7.dll
    [[ -f $mint_hook_source ]] || fail 'drg-mint MintHook/x3daudio1_7.dll is missing'
    mint_hook_digest=$(sha256sum "$mint_hook_source" | cut -d' ' -f1)
    [[ $mint_hook_digest == 796deb2fdd4d5c2acad1fb6f16721817a5dc6feb388626e2200aae666104be7d ]] \
        || fail 'drg-mint MintHook/x3daudio1_7.dll does not match the approved upstream blob'
    mint_notice=$module_dir/THIRD-PARTY-MINT.txt
    [[ -f $mint_notice ]] || fail 'drg-mint THIRD-PARTY-MINT.txt is missing'
    grep -q 'Copyright (c) 2023 Truman Kilen' "$mint_notice" \
        && grep -q 'Permission is hereby granted' "$mint_notice" \
        || fail 'drg-mint THIRD-PARTY-MINT.txt is not the MIT notice'
done

echo 'nightly-catalog: building fresh Release native sidecar'
cargo_home=${CARGO_HOME:-${HOME:-}/.cargo}
rustup_home=${RUSTUP_HOME:-${HOME:-}/.rustup}
net_remaps=("$workspace=/_/workspace")
[[ -n $cargo_home ]] && net_remaps+=("$cargo_home=/_/cargo")
[[ -n $rustup_home ]] && net_remaps+=("$rustup_home=/_/rustup")
[[ -n ${HOME:-} ]] && net_remaps+=("$HOME=/_/home")
net_encoded=$(encoded_remap_flags "${net_remaps[@]}")
if ! (
    cd "$modules_repo/net" || exit 1
    env -u RUSTFLAGS -u CARGO_BUILD_RUSTFLAGS -u CARGO_TARGET_DIR \
        -u CARGO_TARGET_X86_64_UNKNOWN_LINUX_GNU_RUSTFLAGS \
        CARGO_ENCODED_RUSTFLAGS="$net_encoded" \
        ../scripts/build-net.sh --locked
); then
    fail 'native sidecar build failed'
fi

echo "nightly-catalog: building ${#rows[@]} modules for $rid from source"
for row in "${rows[@]}"; do
    IFS=$'\t' read -r id version module_dir project <<<"$row"
    output=$stage/modules/$id
    mkdir -p -- "$output" || fail "cannot stage $id"
    echo "nightly-catalog: publish $id $version"
    publish_args=(
        --configuration Release
        --self-contained false
        --runtime "$rid"
        -m:1
        --artifacts-path "$work/artifacts"
        -p:ModuleVersion="$version"
        -p:DebugType=None
        -p:DebugSymbols=false
        -p:Deterministic=true
        --output "$output"
        --nologo -v:q
    )
    # A comma in a -p: argument starts another MSBuild property. Supply the map as one value.
    PathMap="$path_map" dotnet publish "$project" "${publish_args[@]}" || fail "module publish failed: $id"
    PathMap="$path_map" ROOK_ARTIFACTS_ROOT="$work/artifacts" \
        "$rook_root/scripts/package-module-view.sh" "$module_dir" "$output" "$version" \
        || fail "desktop view packaging failed: $id"
    cmp -s -- "$module_dir/module.json" "$output/module.json" \
        || fail "staged module.json differs from its source: $id"
    for descriptor in components.json sandbox.grants.json; do
        if [[ -f $module_dir/$descriptor ]]; then
            [[ -f $output/$descriptor ]] || fail "$id package is missing $descriptor"
            cmp -s -- "$module_dir/$descriptor" "$output/$descriptor" \
                || fail "$id $descriptor differs from its source"
        elif [[ -e $output/$descriptor ]]; then
            fail "$id package contains an unexpected $descriptor"
        fi
    done
    cp "$modules_repo/LICENSE" "$output/LICENSE-MPL-2.0.txt"
    if [[ -f $module_dir/../../THIRD-PARTY.md ]]; then
        cp "$module_dir/../../THIRD-PARTY.md" "$output/THIRD-PARTY.md"
    fi
    if [[ $id == drg-mint && ! -f $output/THIRD-PARTY-MINT.txt ]]; then
        fail 'drg-mint package is missing THIRD-PARTY-MINT.txt'
    fi
    find "$output" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
done

echo 'nightly-catalog: checking module provenance and stripping shared assemblies'
"$rook_root/scripts/check-module-provenance.sh" --strip "$stage" \
    || fail 'module provenance validation failed'

echo 'nightly-catalog: checking staged modules for private build paths'
collect_private_path_args
python3 "$script_dir/check-private-paths.py" \
    --root "$stage" \
    --root "$registry_dir/modules" \
    --root "$registry_dir/source.json" \
    "${PRIVATE_PATH_ARGS[@]}" \
    || fail 'private build path embedded in staged module files'

echo 'nightly-catalog: signing and archiving modules'
for row in "${rows[@]}"; do
    IFS=$'\t' read -r id version module_dir project <<<"$row"
    output=$stage/modules/$id
    echo "nightly-catalog: sign $id $version"
    "$rook_root/scripts/sign-module.sh" "$output" "$module_key" \
        || fail "module signing failed: $id"
    jq -e --arg id "$id" --arg version "$version" \
        '.id == $id and .version == $version
         and .signatureVersion == 6 and .packageFormat == 2
         and .signatureAlgorithm == "ecdsa-p256-sha256"
         and (.signature | type == "string" and length > 0)' \
        "$output/module.json" >/dev/null \
        || fail "signed module manifest is incomplete: $id"
    for descriptor in components.json sandbox.grants.json; do
        if [[ -f $module_dir/$descriptor ]]; then
            cmp -s -- "$module_dir/$descriptor" "$output/$descriptor" \
                || fail "$id $descriptor changed before packaging"
        fi
    done
    archive=$registry_dir/packages/$id-$version.tar.gz
    tar --hard-dereference --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
        -C "$stage/modules" -czf "$archive" "$id" \
        || fail "module archive failed: $id"
    [[ -s $archive ]] || fail "module archive is empty: $id"
done

echo 'nightly-catalog: building signed schema 3 registry document'
python3 "$registry_repo/scripts/build-registry.py" \
    --dir "$registry_dir" \
    --modules modules \
    --packages packages \
    --out registry.json \
    --name 'Rook Nightly' \
    --expires-days 90 \
    --key "$registry_key" || fail 'registry document build failed'

echo 'nightly-catalog: validating registry and signed archive contents'
python3 "$script_dir/build-nightly-catalog-metadata.py" validate \
    --registry-dir "$registry_dir" \
    --plan "$plan" || fail 'catalog validation failed'

echo 'nightly-catalog: checking catalog archives for private build paths'
python3 "$script_dir/check-private-paths.py" \
    --root "$registry_dir" \
    "${PRIVATE_PATH_ARGS[@]}" \
    || fail 'private build path embedded in catalog archives'

mkdir -p -- "$out/registries" || fail 'cannot create output registry root'
mv -- "$registry_dir" "$out/registries/nightly" || fail 'cannot place nightly child registry'
rm -rf -- "$work" || fail 'cannot remove build staging directory'
work=

top_entries=$(find "$out" -mindepth 1 -maxdepth 1 -printf '%f\n' | sort | tr '\n' ' ')
[[ $top_entries == 'registries ' ]] \
    || fail "output directory has unexpected top-level entries: ${top_entries:-<empty>}"
nightly_entries=$(find "$out/registries/nightly" -mindepth 1 -maxdepth 1 -printf '%f\n' \
    | sort | tr '\n' ' ')
[[ $nightly_entries == 'modules packages registry.json source.json ' ]] \
    || fail "child registry has unexpected entries: ${nightly_entries:-<empty>}"
if [[ -n $(find "$out" -name '*.pem' -print -quit) ]]; then
    fail 'private key material is present in the output directory'
fi

printf 'nightly-catalog: %s signed modules written\n' "${#rows[@]}"
printf 'nightly-catalog: child registry %s\n' "$out/registries/nightly/registry.json"
