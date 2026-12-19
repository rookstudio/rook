#!/usr/bin/env bash
# Build this checkout and install it for the current user in one step. This is the development
# install path: it packages the same archive `gate.sh` publishes and hands it to the release
# installer, so the CLI tree, completion frontend and base modules land exactly as a release does.
#
# Usage:
#   scripts/install-local.sh [--archive ARCHIVE] [--with-modules [--modules LIST]] [--completion SHELL]
#   scripts/install-local.sh --uninstall
#
# --archive installs an existing archive instead of building; the sibling .sha256 is verified.
# --with-modules installs every module package built under sibling rook-games and rook-modules
# checkouts (artifacts/modules/*.tar.gz), newest version per id, after the CLI. --modules takes a
# comma-separated list of module ids to install only those and implies --with-modules. Bundled
# module ids are skipped: the base archive already owns them.
# --completion defaults to the current shell when it is zsh, bash, fish or PowerShell, so a local
# reinstall replaces a stale live-calling completion script with the rl-complete frontend. Pass
# `none` to skip it.
set -euo pipefail
cd "$(dirname "$0")/.."

archive=""
build=true
with_modules=false
module_filter=""
uninstall=false
completion=auto
while [ $# -gt 0 ]; do
    case "$1" in
        --archive)
            [ "$#" -ge 2 ] || { printf 'install-local: --archive needs a path\n' >&2; exit 2; }
            archive=$2
            build=false
            shift 2
            ;;
        --archive=*)
            archive=${1#*=}
            build=false
            shift
            ;;
        --with-modules)
            with_modules=true
            shift
            ;;
        --modules)
            [ "$#" -ge 2 ] || { printf 'install-local: --modules needs a comma-separated id list\n' >&2; exit 2; }
            module_filter=${2//,/ }
            with_modules=true
            shift 2
            ;;
        --modules=*)
            module_filter=${1#*=}
            module_filter=${module_filter//,/ }
            with_modules=true
            shift
            ;;
        --completion)
            [ "$#" -ge 2 ] || { printf 'install-local: --completion needs a shell\n' >&2; exit 2; }
            completion=$2
            shift 2
            ;;
        --completion=*)
            completion=${1#*=}
            shift
            ;;
        --uninstall)
            uninstall=true
            shift
            ;;
        -h|--help)
            sed -n '2,17p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'install-local: unknown option %s\n' "$1" >&2
            exit 2
            ;;
    esac
done

if [ "$completion" = auto ]; then
    completion=${SHELL##*/}
    case "$completion" in
        pwsh) completion=powershell ;;
        zsh|bash|fish|powershell) ;;
        *) completion="" ;;
    esac
fi
[ "$completion" = none ] && completion=""

step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }
fail() { printf '\n\033[31mINSTALL FAILED\033[0m — %s\n' "$1" >&2; exit 1; }

if [ "$uninstall" = true ]; then
    exec ./scripts/install.sh --uninstall
fi

if [ "$build" = true ]; then
    step 'package the current checkout'
    ./scripts/package-cli.sh || fail 'packaging failed'
    archive=artifacts/rl-linux-x64.tar.gz
fi

[ -f "$archive" ] || fail "archive not found: $archive"

step 'install CLI'
install_args=()
[ -z "$completion" ] || install_args+=(--completion "$completion")
./scripts/install.sh "${install_args[@]}" "$archive" || fail 'install.sh failed'

rl_bin="$HOME/.local/bin/rl"
[ -x "$rl_bin" ] || fail "installer did not create $rl_bin"
step 'verify'
"$rl_bin" --version || fail 'installed rl did not start'
"$rl_bin" --no-color module list >/dev/null || fail 'installed rl could not list its modules'

if [ "$with_modules" = true ]; then
    step 'install locally built modules'
    games_root=${ROOK_GAMES_ROOT:-../rook-games}
    modules_root=${ROOK_MODULES_ROOT:-../rook-modules}
    bundled=' library library.local sharing proton '
    order=' accounts accounts.microsoft accounts.elyby steam loaders thunderstore recipes library discord netplay '
    declare -A picked=()
    command -v jq >/dev/null || fail 'jq is required to read module package manifests'
    while IFS= read -r package; do
        [ -n "$package" ] || continue
        id=$(tar -xOzf "$package" --wildcards '*/module.json' 2>/dev/null \
            | jq -r '.id // empty')
        [ -n "$id" ] || fail "package has no module.json: $package"
        case "$bundled" in *" $id "*) continue ;; esac
        previous=${picked[$id]:-}
        if [ -z "$previous" ] || [ "$package" -nt "$previous" ]; then
            picked[$id]=$package
        fi
    done < <(
        find "$games_root"/games/*/artifacts/modules "$modules_root/artifacts/modules" \
            -maxdepth 1 -type f -name '*.tar.gz' 2>/dev/null | sort
    )
    [ "${#picked[@]}" -gt 0 ] || fail \
        'no module packages found; build them in rook-games/rook-modules first'
    if [ -n "$module_filter" ]; then
        declare -A selected=()
        for id in $module_filter; do
            case "$bundled" in
                *" $id "*)
                    printf 'install-local: %s is bundled in the base archive; skipping\n' "$id" >&2
                    continue
                    ;;
            esac
            [ -n "${picked[$id]:-}" ] || fail "no local package found for module '$id'"
            selected[$id]=${picked[$id]}
        done
        [ "${#selected[@]}" -gt 0 ] || fail '--modules selected only bundled ids'
        unset picked
        declare -A picked=()
        for id in "${!selected[@]}"; do
            picked[$id]=${selected[$id]}
        done
    fi
    install_ids=()
    for id in $order; do
        if [ -n "${picked[$id]:-}" ]; then
            install_ids+=("$id")
        fi
    done
    while IFS= read -r id; do
        case " $order " in *" $id "*) ;; *) install_ids+=("$id") ;; esac
    done < <(printf '%s\n' "${!picked[@]}" | sort)
    for id in "${install_ids[@]}"; do
        printf '  %s\n' "$id"
        "$rl_bin" module install --replace "${picked[$id]}" >/dev/null \
            || fail "module install failed for $id"
    done
    "$rl_bin" --no-color module list || fail 'module list failed after install'
fi

printf '\ninstalled %s\n' "$("$rl_bin" --version)"
