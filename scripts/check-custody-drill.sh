#!/usr/bin/env bash
# Hermetic custody drill: verify the four public anchors agree, exercise the update rotation
# window, and run the registry/revocation and module-feed producers with throwaway keys. The
# official private keys are never read. This is the executable part of the PR-5 runbook; required
# reviewers, offline backup and the two-person release acknowledgement remain operator controls.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
registry="${RookRegistryRoot:-$root/../rook-registry}"
modules="${RookModulesRoot:-$root/../rook-modules}"

step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }

step 'public anchors agree'
"$root/scripts/check-trust-anchors.sh"

step 'update and manifest rotation'
"$root/scripts/check-release-signing.sh"

step 'registry, revocation and feed publication'
if [ ! -x "$registry/scripts/test-release-registry.sh" ]; then
    printf 'check-custody-drill: %s/scripts/test-release-registry.sh is missing\n' "$registry" >&2
    exit 1
fi
(cd "$registry" && ./scripts/test-release-registry.sh)

step 'module feed key and signature'
if [ ! -x "$modules/scripts/test-package-pack-feed.sh" ]; then
    printf 'check-custody-drill: %s/scripts/test-package-pack-feed.sh is missing\n' "$modules" >&2
    exit 1
fi
(cd "$modules" && ./scripts/test-package-pack-feed.sh)

step 'module signature and revocation anchors'
dotnet test "$root/tests/Re.Modules.Tests/Re.Modules.Tests.csproj" \
    --configuration Release --nologo -m:1 \
    --filter "FullyQualifiedName~ModuleRevocationDualAnchorTests|FullyQualifiedName~ModuleSignatureVersionTests"

printf '\n\033[32mCUSTODY DRILL GREEN\033[0m — four roles checked with throwaway keys\n'
