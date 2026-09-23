#!/usr/bin/env bash
# The opt-in live suite: proofs that reach real vendors and a real JVM, which is why they sit outside
# launcher.slnx and never touch the hermetic gate (gate.sh) — a build machine cannot be assumed to
# have network, a JDK, or a display, and a flaky live dependency must never be able to redden green.
#
# Run it by hand when a publisher's contract might have drifted, or before a release, on a machine
# that does have those things. A missing dependency is a loud failure here, not a skip: these tests
# assert a live contract, so "could not check" must never read as "checked and passed".
#
# What it holds:
#   - Mojang metadata: the pinned 1.20.1 component still matches Mojang's published manifest.
#   - live-vendor managed Java: our own engine resolves a verified runtime plan from the real vendor,
#     the path the acceptance journey substitutes a canned resolver for — Mojang for the pinned
#     version, and Adoptium's v3 API translated through the ecosystem planner (Dependency=Adoptium).
#   - JVM process tree: a real non-headless JVM under Xvfb, and cancellation removes the whole tree
#     (needs java, xvfb-run, Xvfb, xauth on PATH).
set -euo pipefail

cd "$(dirname "$0")"

fail() { printf '\n\033[31mLIVE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }

# One optional narrowing argument, forwarded as an xUnit filter, so a caller with no display can run
# just the network proofs: ./live.sh 'Category=Live&Dependency=Mojang'
filter="${1:-Category=Live}"

step "building the live suite (outside launcher.slnx)"
dotnet build tests/Re.Live.Tests/Re.Live.Tests.csproj --nologo || fail 'build'

step "running live tests: ${filter}"
dotnet test tests/Re.Live.Tests/Re.Live.Tests.csproj \
  --no-build --filter "$filter" --nologo || fail 'live tests'

printf '\n\033[32mLIVE GREEN\033[0m — the checked live contracts still hold\n'
