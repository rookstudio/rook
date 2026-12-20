#!/usr/bin/env bash
# Render deterministic Avalonia gallery screenshots and refresh the generated OpenPencil Current page.
set -euo pipefail
cd "$(dirname "$0")/.."

out="artifacts/design/current"
update_fig=true
scoped=false
gallery_args=()
while [ "$#" -gt 0 ]; do
    case "$1" in
        --out)
            [ "$#" -ge 2 ] || { echo "design-shots.sh: --out needs a directory" >&2; exit 2; }
            out=$2
            shift 2
            ;;
        --no-fig)
            update_fig=false
            shift
            ;;
        --themes|--only|--size|--scale)
            [ "$#" -ge 2 ] || { echo "design-shots.sh: $1 needs a value" >&2; exit 2; }
            scoped=true
            gallery_args+=("$1" "$2")
            shift 2
            ;;
        --help|-h)
            echo "usage: design-shots.sh [--out DIR] [--themes light,dark] [--only story1,story2]"
            echo "                       [--size WIDTHxHEIGHT] [--scale 1|1.25|1.5|2] [--no-fig]"
            echo "Scoped renders (--themes, --only, --size, --scale) keep unrelated PNGs and skip the Current page."
            exit 0
            ;;
        *)
            echo "design-shots.sh: unknown argument: $1" >&2
            exit 2
            ;;
    esac
done

mkdir -p "$out"
if [ "$scoped" = false ]; then
    find "$out" -maxdepth 1 -type f -name '*.png' -delete
fi
dotnet run --project apps/desktop/Rook.Desktop.Gallery/Rook.Desktop.Gallery.csproj -- \
    --out "$out" "${gallery_args[@]}"

if [ "$update_fig" = true ]; then
    if [ "$scoped" = true ]; then
        echo "design-shots.sh: skipped the generated Current page for a scoped render" >&2
    elif command -v openpencil >/dev/null 2>&1; then
        python3 scripts/design_sync.py --current "$out"
    else
        echo "design-shots.sh: openpencil not found; skipped the generated Current page" >&2
    fi
fi
