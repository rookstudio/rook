#!/usr/bin/env bash
# Real-helper launch-protocol and framed-channel adversarial fuzzer for the Linux x86-64
# rook-sandbox helper. Compiles static fake/evil worker fixtures and launches them only through
# the real release-owned helper with valid or malformed launch requests under bounded deadlines.
# Run inside a transient delegated systemd user service so delegated cgroup controllers exist:
#   systemd-run --user --wait --pipe --collect --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor -- ./scripts/check-sandbox-protocol-fuzz.sh --no-build
#
# Exit codes: 0 qualified; 3 host controls unavailable (fail-closed); 1 failed/surprise.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if ! command -v python3 >/dev/null 2>&1; then
    printf 'check-sandbox-protocol-fuzz: python3 is required\n' >&2
    exit 1
fi
exec python3 "$root/scripts/sandbox_protocol_fuzz.py" --repo-root "$root" "$@"
