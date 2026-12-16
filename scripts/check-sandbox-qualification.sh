#!/usr/bin/env bash
# Standalone Linux x86-64 sandbox qualification harness. Not wired into the repository gate.
# It locates or builds the release-owned native helper, builds the committed static probe
# fixture, runs the real helper with the bounded managed profile request under a finite
# deadline, and writes artifacts/sandbox-qualification.json (or --report PATH).
#
# Exit codes: 0 = helper confined and the probe passed all controls; 3 = host controls
# unavailable or helper returned typed sandbox.unavailable; 1 = malformed request, hostile
# surprise or other qualification failure. Unavailable is never qualified.
#
# A plain systemd user scope may lack delegated controllers. To exercise the real profile on
# systemd 262+, run inside a transient delegated service with a process subgroup:
#   systemd-run --user --wait --pipe --property=Delegate=yes \
#     --property=DelegateSubgroup=supervisor -- scripts/check-sandbox-qualification.sh --no-build
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v python3 >/dev/null 2>&1; then
    printf 'check-sandbox-qualification: python3 is required\n' >&2
    exit 1
fi

exec python3 "$root/scripts/sandbox_qualification.py" --repo-root "$root" "$@"
