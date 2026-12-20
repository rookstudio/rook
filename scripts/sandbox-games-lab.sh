#!/usr/bin/env bash
# Standalone read-only sandbox lab for two real installed games (Minecraft/ElyPrismLauncher
# and Terraria/tModLoader). Serializes shared project builds and publishes the test-only
# worker/runner before invoking the Python harness.
#
# Run inside a delegated systemd user service when the plain scope lacks cgroup controllers:
#   systemd-run --user --wait --pipe --collect --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor --working-directory "$PWD" -- \
#     ./scripts/sandbox-games-lab.sh --no-build
#
# Exit codes: 0 passed; 3 host controls unavailable (fail-closed); 1 failed/surprise.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
if [[ ${ROOK_BUILD_LOCK_HELD:-} != 1 ]]; then
    exec ./workspace/with-build-lock.sh ./scripts/sandbox-games-lab.sh "$@"
fi
export MSBUILDDISABLENODEREUSE=1
exec python3 "$root/tools/Re.SandboxGamesLab/lab.py" "$@"
