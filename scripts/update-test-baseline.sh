#!/usr/bin/env bash
# Regenerate tests/test-baseline.txt from a full local test run. The baseline is the recorded
# promise of the suite: `gate.sh` fails when any assembly's passed+skipped total drops below it,
# so shrinking a suite is a reviewed commit that changes this file on purpose.
#
# Run it after adding or deleting tests, then review the diff. It deliberately runs the same
# serial, no-build suite the gate does; build first with `dotnet build`.
set -euo pipefail
cd "$(dirname "$0")/.."

out=tests/test-baseline.txt
log=$(mktemp)
tmp="$out.tmp.$$"
trap 'rm -f "$log" "$tmp"' EXIT

dotnet test --nologo --no-build -m:1 2>&1 | tee "$log"

awk -f scripts/test-baseline.awk "$log" >"$tmp"
[ -s "$tmp" ] || {
    printf 'update-test-baseline: no test summary found; is the solution built?\n' >&2
    exit 1
}
mv "$tmp" "$out"
printf 'wrote %s (%s assemblies)\n' "$out" "$(wc -l <"$out")"
