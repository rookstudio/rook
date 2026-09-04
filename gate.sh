#!/usr/bin/env bash
# The single authority on whether the app is green. Run it before every push and after every slice;
# CI, when a remote exists, runs exactly this and nothing of its own.
#
# It gates the SDK first: the app consumes launcher-core by project reference, so a green app over a
# red core measures nothing. Pass --app-only to skip that (for iterating on the app alone; the full
# gate is what counts before a push).
#
# What it holds that `dotnet test` alone does not: the SKIP COUNT against a recorded baseline, in
# BOTH directions. A new skip means a promise was parked without a decision; a vanished skip means a
# parked promise was deleted rather than kept, which is the one edit the invariant files forbid.
# Changing the baseline is therefore a commit, reviewable on its own.
set -euo pipefail

cd "$(dirname "$0")"

# Deliberate, not incidental: raise it only together with the Skip that justifies it, and lower it
# only when the mechanism arrived and the test turned green on its own. The ten invariants live in
# this suite (Re.Host.Tests/KernelInvariants.cs), which is why a silent skip here is the most
# expensive one in the project.
EXPECTED_SKIPS=0

fail() { printf '\n\033[31mGATE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }

if [ "${1:-}" != '--app-only' ] && [ -x ../launcher-core/gate.sh ]; then
    step 'gating the SDK first (launcher-core)'
    ../launcher-core/gate.sh || fail 'launcher-core is red; the app cannot be green over it'
fi

step 'english-only content'
# A rule about prose is the easiest rule to forget, so it is mechanical: no Cyrillic in a tracked
# file. Other non-ASCII is deliberate and stays — this script prints » and the docs quote §7.1.
if git rev-parse --git-dir >/dev/null 2>&1; then
    if offenders=$(git ls-files -z | xargs -0 grep -lP '[\x{0400}-\x{04FF}]' 2>/dev/null) &&
       [ -n "$offenders" ]; then
        fail "Cyrillic in tracked files (repository content is English):
$offenders"
    fi
else
    printf '  not a git repository — content check skipped\n'
fi

step 'build (warnings are errors)'
dotnet build --nologo || fail 'build'

step 'test'
log=$(mktemp)
trap 'rm -f "$log"' EXIT
dotnet test --nologo --no-build 2>&1 | tee "$log" || fail 'tests'

# One summary line per test assembly: "Failed: 0, Passed: 19, Skipped: 0, Total: 19".
# `|| true` on purpose: a missing summary must reach the explicit check below with its own message,
# not die on `set -e` with none.
sum() { grep -oE "$1: *[0-9]+" "$log" | grep -oE '[0-9]+' | paste -sd+ - | bc || true; }
skipped=$(sum Skipped)
passed=$(sum Passed)
[ -n "$skipped" ] && [ -n "$passed" ] ||
  fail 'no test summary found — the runner changed its output, so this script must be fixed rather
  than trusted: a gate that cannot read the result must never report green'

step "result: ${passed} passed, ${skipped} skipped (baseline ${EXPECTED_SKIPS})"
[ "$skipped" -eq "$EXPECTED_SKIPS" ] || fail \
  "skip count is ${skipped}, baseline is ${EXPECTED_SKIPS}. A new skip needs a recorded reason; a
  missing one needs proof the mechanism arrived. Change EXPECTED_SKIPS in its own commit."

printf '\n\033[32mGATE GREEN\033[0m — launcher: %s passed, %s skipped\n' "$passed" "$skipped"
