#!/usr/bin/env bash
# Static policy check: NuGet publication is never implicit. The only workflow allowed to call
# publish-sdk.sh must require NUGET_PUBLISH_APPROVED=true and the protected production environment.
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
grep -qF -- 'environment: production' "$workflow" || {
    printf 'check-nuget-approval: publish job does not use the protected production environment\n' >&2
    exit 1
}

guard_line=$(grep -nF -- 'NUGET_PUBLISH_APPROVED' "$workflow" | head -n 1 | cut -d: -f1)
publish_line=$(grep -nF -- 'publish-sdk.sh' "$workflow" | head -n 1 | cut -d: -f1)
[ -n "$guard_line" ] && [ -n "$publish_line" ] && [ "$guard_line" -lt "$publish_line" ] || {
    printf 'check-nuget-approval: the approval guard is not before publish-sdk.sh\n' >&2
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
