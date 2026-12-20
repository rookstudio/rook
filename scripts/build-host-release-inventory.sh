#!/usr/bin/env bash
# Generate the protected host release inventory for the bundled launcher base modules, or verify
# an existing publish tree's inventory. The bundled base is published by publish-modules.sh from
# this checkout and the sibling rook-modules checkout; registry-only add-ons, games and the
# developer module never enter the host inventory.
#
# Usage: scripts/build-host-release-inventory.sh --out FILE [--rid RID] [--publish-dir DIR]
#                                              [--tool Re.ReleaseInventory.dll]
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
rid="linux-x64"
out=""
publish_dir=""
inventory_tool="${RL_RELEASE_INVENTORY_TOOL:-}"
modules_root="${ROOK_MODULES_ROOT:-$root/../rook-modules}"

fail() {
    printf 'build-host-release-inventory: %s\n' "$*" >&2
    exit 1
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --rid) [ "$#" -ge 2 ] || fail "--rid needs a value"; rid=$2; shift 2 ;;
        --out) [ "$#" -ge 2 ] || fail "--out needs a path"; out=$2; shift 2 ;;
        --publish-dir) [ "$#" -ge 2 ] || fail "--publish-dir needs a path"; publish_dir=$2; shift 2 ;;
        --tool|--inventory-tool)
            [ "$#" -ge 2 ] || fail "--tool needs a path"
            inventory_tool=$2
            shift 2
            ;;
        -h|--help)
            sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *) fail "unknown argument $1" ;;
    esac
done
[ -n "$rid" ] || fail "RID cannot be empty"
[ -n "$out" ] || fail "--out is required"
for tool in dotnet jq openssl tar sha256sum; do
    command -v "$tool" >/dev/null || fail "$tool is required"
done

if [ -z "$inventory_tool" ]; then
    for candidate in \
        "$root/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll" \
        "$root/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"; do
        if [ -f "$candidate" ]; then
            inventory_tool=$candidate
            break
        fi
    done
fi
[ -n "$inventory_tool" ] && [ -f "$inventory_tool" ] || fail \
    "Re.ReleaseInventory tool not found; build tools/Re.ReleaseInventory or pass --tool"

run_tool() {
    case "$inventory_tool" in
        *.dll) dotnet "$inventory_tool" "$@" ;;
        *) "$inventory_tool" "$@" ;;
    esac
}

scratch=""
cleanup() {
    [ -z "$scratch" ] || rm -rf "$scratch"
}
trap cleanup EXIT

if [ -z "$publish_dir" ]; then
    scratch=$(mktemp -d "${TMPDIR:-/tmp}/rook-host-release.XXXXXX")
    publish_dir="$scratch/publish"
    mkdir -p "$publish_dir"
    [ -x "$root/scripts/publish-modules.sh" ] || fail "scripts/publish-modules.sh is missing"
    [ -d "$modules_root/modules" ] || fail "sibling rook-modules checkout is missing at $modules_root"
    (
        cd "$root"
        ROOK_MODULES_ROOT="$modules_root" ./scripts/publish-modules.sh "$publish_dir" --rid "$rid"
    ) || fail "could not publish the bundled base modules for $rid"
fi

[ -d "$publish_dir/modules" ] || fail "$publish_dir/modules is missing"
out=$(realpath -m "$out")
mkdir -p "$(dirname "$out")"
run_tool build "$publish_dir/modules" "rook-host-$rid" "$rid" "$out" |
    sed 's/^/build-host-release-inventory: /' >&2 ||
    fail "could not generate the host release inventory"
[ -s "$out" ] || fail "host release inventory $out is missing"
run_tool verify "$out" "$publish_dir/modules" >/dev/null ||
    fail "generated host release inventory does not match the bundled modules"
printf '%s\n' "$out"
