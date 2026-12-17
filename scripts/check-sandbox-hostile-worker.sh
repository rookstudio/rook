#!/usr/bin/env bash
# Hostile managed .NET worker qualification harness for the Linux x86-64 sandbox helper. It
# publishes the self-contained hostile worker fixture and runs it through the real planner,
# executor, helper and strict framed host channel. Run inside a delegated systemd user service
# when the plain host lacks delegated cgroup controllers:
#   systemd-run --user --wait --pipe --collect --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-hostile-worker.sh --no-build
#
# Exit codes: 0 qualified; 3 host controls unavailable (fail-closed); 1 failed/surprise.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if ! command -v python3 >/dev/null 2>&1; then
    printf 'check-sandbox-hostile-worker: python3 is required\n' >&2
    exit 1
fi
exec python3 "$root/scripts/sandbox_hostile_worker.py" --repo-root "$root" "$@"
