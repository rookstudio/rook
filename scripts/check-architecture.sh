#!/usr/bin/env bash
# The architectural rules that a build cannot infer: the base artifact is game-free, rook-core
# never points at the app, and the presentation/tooling layers keep their dependency direction.
# A rule that is only prose is a rule until the first convenient exception; this script is the
# mechanical version and runs in the launcher gate.
set -euo pipefail
cd "$(dirname "$0")/.."

fail() { printf '\n\033[31mARCHITECTURE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n» %s\n' "$1"; }

step 'rook-core does not reference the app'
core_offenders=$(grep -rnE 'RookRoot|(\.\./)+rook/|(\.\.\\)+rook\\' \
    ../rook-core --include='*.csproj' --include='*.props' --include='*.targets' 2>/dev/null || true)
[ -z "$core_offenders" ] || fail "rook-core points at the launcher:
$core_offenders"

step 'base source names no official game'
# `modules/` here means the bundled modules; game modules live in rook-games and are discovered at
# runtime. The game-name set is owned by workspace.json so this check and the workspace conductor
# cannot drift.
manifest='workspace/workspace.json'
[ -f "$manifest" ] || fail "missing $manifest; the game-free base list is owned by rook/workspace/workspace.json"
command -v jq >/dev/null 2>&1 || fail "jq is required to read $manifest"
game_names=$(jq -r '.gameNames | join("|")' "$manifest")
[ -n "$game_names" ] || fail "$manifest gameNames is empty"
game_offenders=$(grep -rniE "\b($game_names)\b" \
    src modules --include='*.cs' --include='*.json' --include='*.csproj' 2>/dev/null \
    | grep -vE '/(bin|obj)/' || true)
[ -z "$game_offenders" ] || fail "base source names a game:
$game_offenders"

step 'dependency direction'
grep -q 'ProjectReference Include=.*Re\.Application' src/Re.Product/Re.Product.csproj && \
    fail 'Re.Product must not reference Re.Application'
grep -q 'ProjectReference Include=.*Re\.Module\.Sdk' src/Re.Modules/Re.Modules.csproj && \
    fail 'Re.Modules must not reference the SDK bundle'
grep -q 'ProjectReference Include=.*Re\.Product' src/Re.Sharing/Re.Sharing.csproj && \
    fail 'Re.Sharing must reference Re.Module.Contracts, not Re.Product'
grep -q 'ProjectReference Include=.*Re\.Application' src/Re.Platform.Local/Re.Platform.Local.csproj && \
    fail 'Re.Platform.Local must not reference Re.Application'
grep -q 'ProjectReference Include=.*Re\.Cli\.App' src/Re.LauncherHost/Re.LauncherHost.csproj && \
    fail 'Re.LauncherHost must not reference the CLI executable'
grep -q 'ProjectReference Include=.*Re\.LauncherHost' src/Re.Product/Re.Product.csproj && \
    fail 'Re.Product must not reference Re.LauncherHost'
grep -q 'ProjectReference Include=.*Re\.LauncherHost' src/Re.Application/Re.Application.csproj && \
    fail 'Re.Application must not reference Re.LauncherHost'

printf '\n\033[32mARCHITECTURE GREEN\033[0m — game-free base, no upward references\n'
