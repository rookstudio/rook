#!/usr/bin/env bash
# Build the Linux x64 nightly bundle: the packaged CLI release tree, a self-contained desktop
# publish and the Rook SVG mark. Call from any cwd while holding the workspace build lock; this
# script never acquires the lock itself.
#
# Usage: scripts/package-nightly.sh
#
# Output:
#   artifacts/rook-nightly-linux-x64.tar.gz         cli/, app/, rook.svg
#   artifacts/rook-nightly-linux-x64.tar.gz.sha256
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'package-nightly: unknown option %s\n' "$1" >&2
            exit 2
            ;;
    esac
done

rid=linux-x64
cli_archive=artifacts/rl-linux-x64.tar.gz
cli_archive_sums="$cli_archive.sha256"
archive=artifacts/rook-nightly-linux-x64.tar.gz
archive_sums="$archive.sha256"

step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }
fail() { printf '\n\033[31mPACKAGE NIGHTLY FAILED\033[0m — %s\n' "$1" >&2; exit 1; }

stage=""
cleanup() {
    if [ -n "$stage" ]; then
        rm -rf -- "$stage"
    fi
}
trap cleanup EXIT

step 'package CLI release'
./scripts/package-cli.sh || fail 'CLI packaging failed'
[ -f "$cli_archive" ] && [ -s "$cli_archive_sums" ] || \
    fail 'CLI packaging did not produce its archive and checksum'
sha256sum -c "$cli_archive_sums" >/dev/null || fail 'CLI archive checksum mismatch'

stage="$(mktemp -d "${TMPDIR:-/tmp}/rook-nightly.XXXXXX")" || \
    fail 'could not create a fresh staging directory'
mkdir -p "$stage/cli" "$stage/app"

step 'stage CLI release tree'
tar -xzf "$cli_archive" -C "$stage/cli" || fail 'could not extract the CLI release archive'
[ -x "$stage/cli/rl" ] || fail 'staged CLI tree is missing an executable rl'

step "publish desktop ($rid)"
dotnet publish apps/desktop/Rook.Desktop.App/Rook.Desktop.App.csproj \
    --configuration Release \
    --runtime "$rid" \
    --self-contained true \
    -p:PublishSingleFile=false \
    -p:UseAppHost=true \
    -p:DebugSymbols=false \
    -p:DebugType=None \
    -p:GenerateDocumentationFile=false \
    -p:AllowedReferenceRelatedFileExtensions=none \
    --output "$stage/app" \
    --nologo || fail 'desktop publish failed'
[ -x "$stage/app/Rook.Desktop.App" ] || fail 'desktop executable is missing or not executable'
[ ! -L "$stage/app/Rook.Desktop.App" ] || fail 'desktop executable must not be a symbolic link'

step 'stage brand mark'
cp src/Re.Cli.App/Brand/rl.svg "$stage/rook.svg" || fail 'could not copy the Rook brand mark'
[ -s "$stage/rook.svg" ] || fail 'staged brand mark is empty'

step 'validate staging layout'
top_entries="$(find "$stage" -mindepth 1 -maxdepth 1 -printf '%f\n' | sort | tr '\n' ' ')"
[ "$top_entries" = "app cli rook.svg " ] || \
    fail "staging must contain exactly app/, cli/ and rook.svg (found: $top_entries)"
if find "$stage" -mindepth 1 ! -type f ! -type d -print -quit | grep -q .; then
    fail 'staging contains a symbolic link or special file'
fi
if find "$stage" -type f -name '*.pdb' -print -quit | grep -q .; then
    fail 'staging contains debug symbols'
fi

step 'archive nightly bundle'
rm -f "$archive" "$archive_sums"
tar_args=(--hard-dereference --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner)
tar "${tar_args[@]}" -C "$stage" -czf "$archive" cli app rook.svg || \
    fail 'could not archive the nightly bundle'
sha256sum "$archive" >"$archive_sums" || fail 'could not checksum the nightly archive'
[ -s "$archive_sums" ] || fail 'nightly archive checksum is empty'

printf '\npackaged %s\n' "$archive"
printf 'checksum %s\n' "$archive_sums"
