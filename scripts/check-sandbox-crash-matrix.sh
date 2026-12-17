#!/usr/bin/env bash
# Real-process crash/fencing matrix for the host sandbox broker. Not wired into CI.
# Builds tools/Re.SandboxCrashProbe unless --no-build is passed, launches real OS processes,
# SIGKILLs them at deterministic lifecycle markers, reopens durable state, races concurrent
# brokers and injects torn/malformed/oversized durable files. Writes
# artifacts/sandbox-crash-matrix.json (or --report PATH).
#
# Exit codes: 0 = qualified; 3 = host/probe unavailable (fail-closed); 1 = invariant failure.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if ! command -v python3 >/dev/null 2>&1; then
    printf 'check-sandbox-crash-matrix: python3 is required\n' >&2
    exit 1
fi
exec python3 "$root/scripts/sandbox_crash_matrix.py" --repo-root "$root" "$@"
