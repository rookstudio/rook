#!/usr/bin/env bash
# Generate or verify the protected release inventory for one published launcher tree.
# The generator reads manifests, metadata and file trees only; it never loads a module assembly.
set -euo pipefail
cd "$(dirname "$0")/.."

usage() {
    sed -n '2,3p' "$0" | sed 's/^# \{0,1\}//'
}

case "${1:-}" in
    build)
        [ "$#" -eq 3 ] || { usage >&2; exit 2; }
        publish_dir=${2%/}
        rid=$3
        [ -d "$publish_dir/modules" ] || {
            printf 'release-inventory: missing module root %s/modules\n' "$publish_dir" >&2
            exit 1
        }
        version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -1)
        [ -n "$version" ] || { printf 'release-inventory: launcher version is missing\n' >&2; exit 1; }
        release_id=${RL_RELEASE_ID:-rook-$version-$rid}
        dotnet run --project tools/Re.ReleaseInventory/Re.ReleaseInventory.csproj \
            --configuration Release -- \
            build "$publish_dir/modules" "$release_id" "$rid" "$publish_dir/release-inventory.json"
        ;;
    verify)
        [ "$#" -eq 2 ] || { usage >&2; exit 2; }
        publish_dir=${2%/}
        dotnet run --project tools/Re.ReleaseInventory/Re.ReleaseInventory.csproj \
            --configuration Release -- \
            verify "$publish_dir/release-inventory.json" "$publish_dir/modules"
        ;;
    -h|--help)
        usage
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
