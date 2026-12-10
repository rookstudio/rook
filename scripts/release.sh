#!/usr/bin/env bash
# Prepare and tag a launcher release. The tag is the trigger: the release workflow builds the
# signed CLI and desktop artifacts, writes update.json, and publishes the GitHub release.
#
# Usage:
#   scripts/release.sh check
#   scripts/release.sh prepare X.Y.Z[-prerelease][+build]
#   scripts/release.sh tag [--push] [--dry-run]
#   scripts/release.sh sdk-tag [--push] [--dry-run]
#
# The version lives in Directory.Build.props; the desktop pubspec carries the same product version
# with its own build number. SDK packages are released separately with scripts/pack-sdk.sh.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

usage() {
    sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//'
}

die() {
    printf 'release: %s\n' "$1" >&2
    exit 1
}

version() {
    sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -1
}

desktop_version() {
    sed -n 's/^version:[[:space:]]*\([^+]*\).*/\1/p' apps/desktop/pubspec.yaml | head -1
}

daemon_version() {
    sed -n 's/^version = "\([^"]*\)"/\1/p' daemon/Cargo.toml | head -1
}

desktop_default_version() {
    sed -n "s/.*defaultValue: '\([^']*\)'.*/\1/p" apps/desktop/lib/src/version.dart | head -1
}

windows_version() {
    sed -n 's/^#define VERSION_AS_STRING "\([^"]*\)"/\1/p' \
        apps/desktop/windows/runner/Runner.rc | head -1
}

check_versions() {
    current="$(version)"
    [ -n "$current" ] || die 'Directory.Build.props has no Version'
    [ "$(desktop_version)" = "$current" ] || die \
        "desktop pubspec version $(desktop_version) does not match launcher $current"
    [ "$(daemon_version)" = "$current" ] || die \
        "daemon Cargo.toml version $(daemon_version) does not match launcher $current"
    [ "$(desktop_default_version)" = "$current" ] || die \
        "desktop version.dart default $(desktop_default_version) does not match launcher $current"
    [ "$(windows_version)" = "$current" ] || die \
        "Windows Runner.rc version $(windows_version) does not match launcher $current"
    grep -q "^version = \"$current\"$" daemon/Cargo.lock || die \
        "daemon Cargo.lock does not carry rookd $current; run cargo update --workspace"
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
        # Windows resources take a numeric version: parse the core before any -prerelease/+build.
        numeric="${target%%[-+]*}"
        major="${numeric%%.*}"
        rest="${numeric#*.}"
        minor="${rest%%.*}"
        patch="${rest#*.}"
        # The desktop build number is its own counter; an explicit +build overrides it.
        if [[ "$target" == *+* ]]; then
            pub_version="$target"
        else
            pub_version="$target+1"
        fi
        sed -i.bak -E "s:<Version>[^<]+</Version>:<Version>$target</Version>:" \
            Directory.Build.props
        rm -f Directory.Build.props.bak
        sed -i.bak -E "s|^version:[[:space:]]*[^+]+(\+[0-9]+)?|version: $pub_version|" \
            apps/desktop/pubspec.yaml
        rm -f apps/desktop/pubspec.yaml.bak
        sed -i.bak -E "s|^version = \"[^\"]+\"$|version = \"$target\"|" daemon/Cargo.toml
        rm -f daemon/Cargo.toml.bak
        sed -i.bak -E "/^name = \"rookd\"$/,/^version = / s|^version = \"[^\"]+\"$|version = \"$target\"|" \
            daemon/Cargo.lock
        rm -f daemon/Cargo.lock.bak
        sed -i.bak -E "s|defaultValue: '[^']*'|defaultValue: '$target'|" \
            apps/desktop/lib/src/version.dart
        rm -f apps/desktop/lib/src/version.dart.bak
        sed -i.bak -E \
            -e "s|^#define VERSION_AS_STRING \"[^\"]*\"|#define VERSION_AS_STRING \"$target\"|" \
            -e "s|^#define VERSION_AS_NUMBER [0-9,]+|#define VERSION_AS_NUMBER $major,$minor,$patch,0|" \
            apps/desktop/windows/runner/Runner.rc
        rm -f apps/desktop/windows/runner/Runner.rc.bak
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
            [ "$(desktop_version)" = "$current" ] || die \
                "desktop pubspec version $(desktop_version) does not match launcher $current"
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
