#!/usr/bin/env bash
# Static policy check: stable NuGet publication is never implicit. Prereleases below 1.0.1 are
# allowed unattended; stable versions require NUGET_PUBLISH_APPROVED=true and PLATFORM_RELEASED=true.
# The only workflow allowed to call publish-sdk.sh is the SDK release workflow.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
workflow="$root/.github/workflows/sdk-release.yml"
[ -f "$workflow" ] || {
    printf 'check-nuget-approval: %s is missing\n' "$workflow" >&2
    exit 1
}

grep -qF -- 'NUGET_PUBLISH_APPROVED:-}' "$workflow" || {
    printf 'check-nuget-approval: SDK release does not read NUGET_PUBLISH_APPROVED\n' >&2
    exit 1
}
grep -qF -- '= "true"' "$workflow" || {
    printf 'check-nuget-approval: SDK release does not require the approval value true\n' >&2
    exit 1
}
grep -qF -- 'needs: approval' "$workflow" || {
    printf 'check-nuget-approval: publish job is not behind the approval job\n' >&2
    exit 1
}
grep -qF -- 'environment: nuget-production' "$workflow" || {
    printf 'check-nuget-approval: publish job does not use the dedicated nuget-production environment\n' >&2
    exit 1
}
if grep -qF -- 'environment: production' "$workflow"; then
    printf 'check-nuget-approval: sdk-release reuses environment: production; keep NuGet trusted publishing in nuget-production\n' >&2
    exit 1
fi
grep -qF -- 'PLATFORM_RELEASED' "$workflow" || {
    printf 'check-nuget-approval: SDK release does not read PLATFORM_RELEASED\n' >&2
    exit 1
}
grep -qF -- '1.0.1-*' "$workflow" || {
    printf 'check-nuget-approval: prerelease version boundary is missing\n' >&2
    exit 1
}

guard_line=$(grep -nF -- 'NUGET_PUBLISH_APPROVED' "$workflow" | head -n 1 | cut -d: -f1)
publish_line=$(grep -nF -- 'publish-sdk.sh' "$workflow" | head -n 1 | cut -d: -f1)
policy_line=$(grep -nF -- 'PLATFORM_RELEASED' "$workflow" | head -n 1 | cut -d: -f1)
[ -n "$guard_line" ] && [ -n "$policy_line" ] && [ -n "$publish_line" ] &&
    [ "$guard_line" -lt "$publish_line" ] && [ "$policy_line" -lt "$publish_line" ] || {
    printf 'check-nuget-approval: the approval/version guards are not before publish-sdk.sh\n' >&2
    exit 1
}

mapfile -t matches < <(grep -R -l -F --include='*.yml' -- 'publish-sdk.sh' "$root/.github/workflows")
[ "${#matches[@]}" -gt 0 ] || {
    printf 'check-nuget-approval: no workflow calls publish-sdk.sh\n' >&2
    exit 1
}
for file in "${matches[@]}"; do
    [ "$file" = "$workflow" ] || {
        printf 'check-nuget-approval: %s also calls publish-sdk.sh\n' "$file" >&2
        exit 1
    }
done

printf 'NuGet approval gate OK\n'
