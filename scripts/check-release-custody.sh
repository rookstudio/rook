#!/usr/bin/env bash
# Static release-custody policy: official signing happens only in the tag-triggered release jobs,
# and those jobs declare the protected `production` environment. NuGet package publication is not
# signing: `sdk-release.yml` uses its own `nuget-production` trusted-publishing environment and must
# not reuse `production`. This check cannot configure the GitHub environments; it proves the
# repository side and fails when a normal workflow starts carrying a signing secret or calling a
# signing script.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
release="$root/.github/workflows/release.yml"
[ -f "$release" ] || {
    printf 'check-release-custody: %s is missing\n' "$release" >&2
    exit 1
}

require() {
    grep -qF -- "$1" "$release" || {
        printf 'check-release-custody: release.yml does not contain %s\n' "$1" >&2
        exit 1
    }
}

require 'tags: ['"'"'v*'"'"']'
require 'environment: production'
require 'secrets.UPDATE_SIGNING_KEY'
require 'secrets.MODULE_SIGNING_KEY'
require 'RL_REQUIRE_SIGNED_MODULES: 1'
require './scripts/sign-release.sh'
require './scripts/build-update-manifest.sh'

feed="$root/.github/workflows/pack-feed.yml"
[ -f "$feed" ] || {
    printf 'check-release-custody: %s is missing\n' "$feed" >&2
    exit 1
}
grep -qF 'environment: production' "$feed" || {
    printf 'check-release-custody: pack-feed.yml has no production environment\n' >&2
    exit 1
}
grep -qF 'secrets.MODULE_SIGNING_KEY' "$feed" || {
    printf 'check-release-custody: pack-feed.yml does not read the module key\n' >&2
    exit 1
}

sdk="$root/.github/workflows/sdk-release.yml"
if [ -f "$sdk" ] && grep -qF 'environment: production' "$sdk"; then
    printf 'check-release-custody: sdk-release.yml reuses the signing production environment; use nuget-production\n' >&2
    exit 1
fi

# The release job must declare the environment before any step runs. A job-level `environment:`
# is the only place GitHub applies required reviewers to the whole job.
python3 - "$release" <<'PY'
import sys

path = sys.argv[1]
lines = open(path, encoding="utf-8").read().splitlines()
job = None
environment = None
for index, line in enumerate(lines):
    if line == "jobs:":
        continue
    if line.startswith("  ") and not line.startswith("    ") and line.rstrip().endswith(":"):
        job = line.strip()[:-1]
    if job == "release" and line.strip() == "environment: production":
        environment = index
        break
if environment is None:
    sys.exit("check-release-custody: release job has no production environment")
PY

# No other workflow may call a release-signing script or carry a signing key. A manual fallback is
# allowed to use the script directly; a workflow is the automated path and must stay tag-only.
for workflow in "$root"/.github/workflows/*.yml; do
    [ "$workflow" = "$release" ] && continue
    [ "$workflow" = "$feed" ] && continue
    if grep -qE 'sign-release\.sh|build-update-manifest\.sh|UPDATE_SIGNING_KEY|MODULE_SIGNING_KEY' "$workflow"; then
        printf 'check-release-custody: %s carries release signing outside release.yml\n' \
            "${workflow#"$root"/}" >&2
        exit 1
    fi
done

# Runtime guard: the update/module signing helpers refuse an official key outside CI unless the
# operator explicitly sets RL_RELEASE_SIGNING=1. A drill key remains unaffected.
grep -qF 'RL_RELEASE_SIGNING' "$root/scripts/sign-release.sh" || {
    printf 'check-release-custody: sign-release.sh has no CI-only key guard\n' >&2
    exit 1
}
grep -qF 'RL_RELEASE_SIGNING' "$root/scripts/sign-module.sh" || {
    printf 'check-release-custody: sign-module.sh has no CI-only key guard\n' >&2
    exit 1
}
grep -qF 'RL_RELEASE_SIGNING' "$root/scripts/build-update-manifest.sh" || {
    printf 'check-release-custody: build-update-manifest.sh has no CI-only key guard\n' >&2
    exit 1
}

printf 'release custody OK\n'
