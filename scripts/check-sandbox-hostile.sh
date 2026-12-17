#!/usr/bin/env bash
# Real-hostile-guest stress harness for the Linux x86-64 sandbox helper. It compiles static
# hostile guests and runs them through the real release-owned rook-sandbox helper: one escape
# battery, concurrent output-flood rounds, and timeout/cancel kill-and-reap stress. Run inside a
# delegated systemd user service when the plain host lacks delegated cgroup controllers:
#   systemd-run --user --wait --pipe --collect --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-hostile.sh --no-build
#
# Exit codes: 0 qualified; 3 host controls unavailable (fail-closed); 1 failed/surprise.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if ! command -v python3 >/dev/null 2>&1; then
    printf 'check-sandbox-hostile: python3 is required\n' >&2
    exit 1
fi
exec python3 "$root/scripts/sandbox_hostile.py" --repo-root "$root" "$@"
