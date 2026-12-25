#!/usr/bin/env bash
# Content fingerprints for the components published by dev.sh.
#
# Each component hashes every tracked or untracked non-ignored file it can consume: source trees,
# project/package configuration, lock files and the packaging scripts. Working-tree content is
# hashed, so edits, additions and deletions invalidate; git-ignored build output does not.
# The dependency sets are deliberately conservative: a shared change may rebuild a component
# that did not strictly need it, but it never reuses a component built from older inputs.
set -euo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
cd "$root"

command -v git >/dev/null || { echo 'dev-inputs: git is required' >&2; exit 1; }

repo_config=(
    .editorconfig Directory.Build.props Directory.Build.targets Directory.Packages.props
    global.json nuget.config packages.lock.json
)

list_repo() {
    local repo=$1 file
    shift
    git -C "$repo" ls-files -z --cached --others --exclude-standard -- "$@" |
        while IFS= read -r -d '' file; do
            [[ -f $repo/$file ]] || continue
            printf '%s\0' "$repo/$file"
        done || {
            echo "dev-inputs: failed to list inputs in $repo" >&2
            return 1
        }
}

digest() {
    local emit=$1
    "$emit" | LC_ALL=C sort -z | xargs -0 -r sha256sum -- | sha256sum | cut -d' ' -f1
}

emit_host() {
    list_repo rook "${repo_config[@]}" src protocol \
        workspace/build-dev.sh workspace/dev-inputs.sh || return 1
    list_repo rook-core "${repo_config[@]}" src || return 1
}

emit_modules() {
    list_repo rook "${repo_config[@]}" src modules protocol \
        apps/desktop/Rook.Desktop.Sdk apps/desktop/Rook.Desktop.Core \
        apps/desktop/Respect.Avalonia.UI \
        scripts/package-module-view.sh scripts/check-module-provenance.sh \
        workspace/build-dev.sh workspace/dev-inputs.sh || return 1
    list_repo rook-core "${repo_config[@]}" src || return 1
    list_repo rook-modules "${repo_config[@]}" libs modules net src \
        ':(exclude,glob)src/DesktopCompanions*' \
        scripts/build-net.sh || return 1
    list_repo rook-games "${repo_config[@]}" \
        ':(glob)games/*/modules/**' ':(glob)games/*/src/**' ':(glob)games/*/Directory.Build.*' || return 1
    list_repo libs/ReLib "${repo_config[@]}" src || return 1
}

emit_desktop() {
    list_repo rook "${repo_config[@]}" src protocol modules apps/desktop \
        workspace/build-dev.sh workspace/dev-inputs.sh || return 1
    list_repo rook-core "${repo_config[@]}" src || return 1
    list_repo rook-modules "${repo_config[@]}" src modules libs || return 1
    list_repo rook-games "${repo_config[@]}" \
        ':(glob)games/*/Desktop/**' \
        ':(glob)games/*/modules/*/EditorContracts.cs' \
        ':(glob)games/*/Directory.Build.*' \
        ':(glob)src/DesktopCompanions*' || return 1
    list_repo libs/ReLib "${repo_config[@]}" src || return 1
}

modules=$(digest emit_modules) || exit 1
host=$(digest emit_host) || exit 1
desktop=$(digest emit_desktop) || exit 1
printf '{"modules":"%s","host":"%s","desktop":"%s"}\n' "$modules" "$host" "$desktop"
