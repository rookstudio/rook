#!/usr/bin/env bash
# Prepare and tag a launcher release. The tag is the trigger: the release workflow builds the
# signed CLI artifact, writes update.json, and publishes the GitHub release.
#
# Usage:
#   scripts/release.sh check
#   scripts/release.sh prepare X.Y.Z[-prerelease][+build]
#   scripts/release.sh tag [--push] [--dry-run]
#   scripts/release.sh sdk-tag [--push] [--dry-run]
#
# The launcher version lives in Directory.Build.props. SDK packages are released separately with
# scripts/pack-sdk.sh.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

usage() {
    sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
}

die() {
    printf 'release: %s\n' "$1" >&2
    exit 1
}

version() {
    sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -1
}

check_versions() {
    current="$(version)"
    [ -n "$current" ] || die 'Directory.Build.props has no Version'
}

require_clean() {
    [ -z "$(git status --porcelain)" ] || die \
        'working tree is not clean; commit or stash the release inputs first'
}

case "${1:-}" in
    version)
        version
        exit 0
        ;;
    check)
        check_versions
        [ -x scripts/build-update-manifest.sh ] || die 'update manifest script is missing'
        [ -x scripts/release-checksums.sh ] || die 'checksum script is missing'
        printf 'release check passed: %s\n' "$current"
        ;;
    prepare)
        [ "$#" -eq 2 ] || { usage >&2; exit 2; }
        target="$2"
        [[ "$target" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$ ]] || die \
            "version must be X.Y.Z, X.Y.Z-prerelease or X.Y.Z+build, got: $target"
        require_clean
        current="$(version)"
        [ -n "$current" ] || die 'Directory.Build.props has no Version'
        [ "$target" != "$current" ] || die "version is already $current"
        sed -i.bak -E "s:<Version>[^<]+</Version>:<Version>$target</Version>:" \
            Directory.Build.props
        rm -f Directory.Build.props.bak
        check_versions
        printf 'prepared launcher %s; review the diff, commit, then run:\n' "$target"
        printf '  scripts/release.sh tag --push\n'
        ;;
    tag|sdk-tag)
        command="$1"
        shift
        push=false
        dry_run=false
        while [ "$#" -gt 0 ]; do
            case "$1" in
                --push) push=true ;;
                --dry-run) dry_run=true ;;
                -h|--help) usage; exit 0 ;;
                *) die "unknown tag option: $1" ;;
            esac
            shift
        done
        require_clean
        if [ "$command" = sdk-tag ]; then
            current=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
                src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -1)
            [ -n "$current" ] || die 'Re.Module.Sdk has no Version'
            tag="sdk-v$current"
            message="Rook SDK $current"
        else
            current="$(version)"
            [ -n "$current" ] || die 'Directory.Build.props has no Version'
            tag="v$current"
            message="Rook $current"
        fi
        git rev-parse -q --verify "refs/tags/$tag" >/dev/null &&
            die "$tag is already tagged"
        if [ "$dry_run" = true ]; then
            printf 'would tag %s at %s\n' "$tag" "$(git rev-parse --short HEAD)"
            exit 0
        fi
        git tag -a "$tag" -m "$message"
        printf 'tagged %s at %s\n' "$tag" "$(git rev-parse --short HEAD)"
        if [ "$push" = true ]; then
            git push origin "$tag"
            printf 'pushed %s; the release workflow now builds and publishes it\n' "$tag"
        else
            printf 'nothing pushed; publish with:\n  git push origin %s\n' "$tag"
        fi
        ;;
    -h|--help)
        usage
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
