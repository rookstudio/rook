#!/usr/bin/env bash
# Regenerate tests/test-baseline.txt from a full local test run. The baseline is the recorded
# promise of the suite: `gate.sh` fails when any assembly's passed+skipped total drops below it,
# so shrinking a suite is a reviewed commit that changes this file on purpose.
#
# Run it after adding or deleting tests, then review the diff. It deliberately runs the same
# serial, no-build suite the gate does; build first with `dotnet build`. Pass explicit test project
# paths to regenerate a baseline while an unrelated project in the solution is temporarily broken.
set -euo pipefail
cd "$(dirname "$0")/.."

out=tests/test-baseline.txt
merge=false
if [ "${1:-}" = --merge ]; then
    merge=true
    shift
fi
log=$(mktemp)
tmp="$out.tmp.$$"
trap 'rm -f "$log" "$tmp"' EXIT

if [ "$#" -gt 0 ]; then
    for project in "$@"; do
        dotnet test "$project" --nologo --no-build -m:1 2>&1 || exit 1
    done | tee "$log"
else
    dotnet test --nologo --no-build -m:1 2>&1 | tee "$log"
fi

awk -f scripts/test-baseline.awk "$log" >"$tmp"
if [ "$merge" = true ] && [ -f "$out" ]; then
    # A partial run keeps assemblies it did not execute. This is for a gate blocked by one
    # unrelated project; a normal baseline regeneration overwrites the whole file.
    while IFS= read -r line || [ -n "$line" ]; do
        case "$line" in ''|'#'*) continue ;; esac
        assembly=${line%%=*}
        grep -q "^${assembly}=" "$tmp" || printf '%s\n' "$line" >>"$tmp"
    done <"$out"
fi
[ -s "$tmp" ] || {
    printf 'update-test-baseline: no test summary found; is the solution built?\n' >&2
    exit 1
}
mv "$tmp" "$out"
printf 'wrote %s (%s assemblies)\n' "$out" "$(wc -l <"$out")"
