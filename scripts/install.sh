#!/usr/bin/env bash
# Install a published rl Linux archive for the current user.
#
# Usage:
#   scripts/install.sh [ARCHIVE]
#   scripts/install.sh --completion bash|zsh|fish [ARCHIVE]
#
# ARCHIVE defaults to artifacts/rl-linux-x64.tar.gz next to this repository. The archive must
# contain ./rl and ./modules/. The launcher is installed under
# ${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/app and exposed as ~/.local/bin/rl.
set -euo pipefail

completion=""
archive=""
uninstall=false
while [ "$#" -gt 0 ]; do
    case "$1" in
        --uninstall)
            uninstall=true
            shift
            ;;
        --completion)
            [ "$#" -ge 2 ] || { printf 'install: --completion needs a shell\n' >&2; exit 2; }
            completion="$2"
            shift 2
            ;;
        --completion=*)
            completion="${1#--completion=}"
            shift
            ;;
        -h|--help)
            sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        -*)
            printf 'install: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            [ -z "$archive" ] || { printf 'install: only one archive may be given\n' >&2; exit 2; }
            archive="$1"
            shift
            ;;
    esac
done

case "$completion" in
    ""|bash|zsh|fish) ;;
    *) printf 'install: unsupported completion shell %s\n' "$completion" >&2; exit 2 ;;
esac

data_root="${XDG_DATA_HOME:-$HOME/.local/share}"
app_root="$data_root/relauncher"
app="$app_root/app"
bin_dir="$HOME/.local/bin"
if [ "$uninstall" = true ]; then
    rm -f "$bin_dir/rl"
    rm -rf "$app"
    printf 'removed rl from %s; product and game data were preserved.\n' "$app"
    exit 0
fi

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/.." && pwd)
archive="${archive:-$repo/artifacts/rl-linux-x64.tar.gz}"

[ -f "$archive" ] || { printf 'install: archive not found: %s\n' "$archive" >&2; exit 1; }
command -v tar >/dev/null || { printf 'install: tar is required\n' >&2; exit 1; }

staging="$app_root/.rl-install.$$"
trap 'rm -rf "$staging"' EXIT

mkdir -p "$staging" "$bin_dir"
if tar -tzf "$archive" | grep -Eq '(^/|(^|/)\.\.(/|$))'; then
    printf 'install: archive contains an unsafe path\n' >&2
    exit 1
fi
tar -xzf "$archive" -C "$staging"
[ -x "$staging/rl" ] || { printf 'install: archive has no executable rl\n' >&2; exit 1; }
[ -d "$staging/modules" ] || { printf 'install: archive has no modules directory\n' >&2; exit 1; }

# Replace the tree by rename so a running rl keeps its old files open until it exits.
old="$app_root/.rl-old.$$"
if [ -d "$app" ]; then mv "$app" "$old"; fi
if ! mv "$staging" "$app"; then
    [ -d "$old" ] && mv "$old" "$app"
    printf 'install: could not move the new tree into place\n' >&2
    exit 1
fi
rm -rf "$old"
ln -sfn "$app/rl" "$bin_dir/rl"

if [ -n "$completion" ]; then
    case "$completion" in
        bash)
            dir="$data_root/bash-completion/completions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion bash > "$dir/rl"
            ;;
        zsh)
            dir="$data_root/zsh/site-functions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion zsh > "$dir/_rl"
            ;;
        fish)
            dir="${XDG_CONFIG_HOME:-$HOME/.config}/fish/completions"
            mkdir -p "$dir"
            "$bin_dir/rl" completion fish > "$dir/rl.fish"
            ;;
    esac
fi

printf 'installed rl at %s\n' "$app/rl"
printf 'run: %s --version\n' "$bin_dir/rl"
case ":$PATH:" in
    *":$bin_dir:"*) ;;
    *) printf 'note: %s is not on PATH\n' "$bin_dir" ;;
esac
