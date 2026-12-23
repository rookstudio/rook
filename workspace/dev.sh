#!/usr/bin/env bash
# Source checkout only. Never install into the user's launcher or module registry.
set -euo pipefail
here=$(dirname "$(realpath "${BASH_SOURCE[0]}")")
cache="$here/../artifacts/dev"
rebuild=true
mode=()
for arg in "$@"; do
    case "$arg" in
        --no-build) rebuild=false ;;
        --check) mode=(--check) ;;
        -h|--help)
            echo 'Usage: ./dev.sh [--no-build] [--check]'
            echo 'Build the local modules, daemon and desktop. Close the window to stop the daemon.'
            echo '  --no-build  reuse the last completed build'
            echo '  --check     verify the daemon and its module inventory without opening a window'
            echo '  ROOK_DEV_PROFILE overrides the persistent dev profile ($XDG_DATA_HOME/rook-dev).'
            exit 0 ;;
        *) echo "dev: unknown argument: $arg (see --help)" >&2; exit 2 ;;
    esac
done

profile=$(realpath -m "${ROOK_DEV_PROFILE:-${XDG_DATA_HOME:-$HOME/.local/share}/rook-dev}")
mkdir -p "$cache"
cache=$(realpath "$cache")
exec 8>"$cache/session.lock"
flock -n 8 || { echo 'dev: a build or session is already running in this checkout' >&2; exit 1; }
unset RL_PROFILE RL_PORTABLE_ROOT RL_MODULES RL_RELEASE_INVENTORY RL_RELEASE_ROOT ROOK_RL_DAEMON_SOCKET
if $rebuild; then
    stage=$(mktemp -d "$cache/build.XXXXXXXX")
    trap 'rm -rf -- "$stage"' EXIT
    "$here/with-build-lock.sh" "$here/build-dev.sh" "$stage" 8>&-
    old=$(readlink "$cache/current" || true)
    ln -s "${stage##*/}" "$stage/link"
    mv -Tf "$stage/link" "$cache/current"
    trap - EXIT
    if [[ $old =~ ^build\.[[:alnum:]]{8}$ && -f $cache/$old/packages.json ]]; then
        rm -rf -- "$cache/$old"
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
