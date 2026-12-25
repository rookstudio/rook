#!/usr/bin/env bash
# Source checkout only. Never install into the user's launcher or module registry.
set -euo pipefail
here=$(dirname "$(realpath "${BASH_SOURCE[0]}")")
cache="$here/../artifacts/dev"
rebuild=true
force=false
mode=()
for arg in "$@"; do
    case "$arg" in
        --no-build) rebuild=false ;;
        --rebuild) force=true ;;
        --check) mode=(--check) ;;
        -h|--help)
            echo 'Usage: ./dev.sh [--no-build] [--rebuild] [--check]'
            echo 'Build the local modules, daemon and desktop, reusing unchanged components from the last completed build.'
            echo 'Close the window to stop the daemon.'
            echo '  --no-build  reuse the last completed build without checking inputs'
            echo '  --rebuild   rebuild every component even when inputs are unchanged'
            echo '              (toolchain changes or nonstandard path overrides)'
            echo '  --check     verify the daemon and its module inventory without opening a window'
            echo '  ROOK_DEV_PROFILE overrides the persistent dev profile ($XDG_DATA_HOME/rook-dev).'
            exit 0 ;;
        *) echo "dev: unknown argument: $arg (see --help)" >&2; exit 2 ;;
    esac
done
if $force && ! $rebuild; then
    echo 'dev: --rebuild cannot be combined with --no-build' >&2
    exit 2
fi

profile=$(realpath -m "${ROOK_DEV_PROFILE:-${XDG_DATA_HOME:-$HOME/.local/share}/rook-dev}")
mkdir -p "$cache"
cache=$(realpath "$cache")
exec 8>"$cache/session.lock"
flock -n 8 || { echo 'dev: a build or session is already running in this checkout' >&2; exit 1; }
unset RL_PROFILE RL_PORTABLE_ROOT RL_MODULES RL_RELEASE_INVENTORY RL_RELEASE_ROOT ROOK_RL_DAEMON_SOCKET

component_complete() {
    local build=$1 component=$2 manifest
    case "$component" in
        modules)
            [[ -x $build/modules/netplay/net/rook-net ]] || return 1
            for manifest in "$build"/modules/*/module.json; do
                [[ -s ${manifest%/*}/provenance.json ]] || return 1
            done
            jq -es --slurpfile expected "$build/packages.json" \
                'length > 0 and (map({id,version}) | sort_by(.id)) == $expected[0]' \
                "$build"/modules/*/module.json >/dev/null 2>&1 ;;
        host) [[ -x $build/host/rl ]] ;;
        desktop) [[ -x $build/desktop/Rook.Desktop.App ]] ;;
        *) return 1 ;;
    esac
}

if $rebuild; then
    current=$(readlink "$cache/current" || true)
    prev=
    if ! $force && [[ $current =~ ^build\.[[:alnum:]]{8}$ && -f $cache/$current/dev-build.json ]]; then
        prev="$cache/$current"
    fi
    inputs=$("$here/dev-inputs.sh")
    changed=()
    if [[ -n $prev ]]; then
        for component in modules host desktop; do
            if ! jq -e --arg c "$component" --argjson new "$inputs" \
                '.schemaVersion == 1 and .inputs[$c] == $new[$c]' "$prev/dev-build.json" >/dev/null ||
                ! component_complete "$prev" "$component"; then
                changed+=("$component")
            fi
        done
    else
        changed=(modules host desktop)
        if $force; then
            echo 'dev: rebuilding all components (--rebuild)'
        fi
    fi
    if [[ -n $prev ]] && ((${#changed[@]} == 0)); then
        echo "dev: reusing last completed build (inputs unchanged)"
    else
        stage=$(mktemp -d "$cache/build.XXXXXXXX")
        trap 'rm -rf -- "$stage"' EXIT
        "$here/with-build-lock.sh" "$here/build-dev.sh" "$stage" "$inputs" "$prev" "${changed[@]}" 8>&-
        ln -s "${stage##*/}" "$stage/link"
        mv -Tf "$stage/link" "$cache/current"
        trap - EXIT
        if [[ $current =~ ^build\.[[:alnum:]]{8}$ && -f $cache/$current/packages.json ]]; then
            rm -rf -- "$cache/$current"
        fi
    fi
fi

build=$(realpath -m "$cache/current")
if [[ ! -x $build/host/rl || ! -x $build/desktop/Rook.Desktop.App || ! -s $build/packages.json ]]; then
    echo 'dev: no complete build. Run ./dev.sh without --no-build.' >&2
    exit 1
fi
export RL_MODULES="$build/modules" RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY=1
export XDG_CONFIG_HOME="$profile/config" PATH="$build/host:$PATH"
export RL_MODULE_PLACEMENT="${RL_MODULE_PLACEMENT:-in-process}"
echo "dev: trusted local sources only; module placement: $RL_MODULE_PLACEMENT"
echo "dev: profile $profile"
exec "$here/run-dev-session.sh" "$build/host/rl" "$build/desktop/Rook.Desktop.App" "$profile" "${mode[@]}"
