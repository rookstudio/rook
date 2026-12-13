#!/usr/bin/env bash
# Publish the SDK packages produced by scripts/pack-sdk.sh to a NuGet feed. Credentials come from
# the environment, never from arguments that end up in a process list.
#
# Usage:
#   NUGET_API_KEY=... scripts/publish-sdk.sh [VERSION]
#   NUGET_SOURCE=https://api.nuget.org/v3/index.json NUGET_API_KEY=... scripts/publish-sdk.sh
set -euo pipefail

cd "$(dirname "$0")/.."
version="${1:-}"
sdk_project=src/Re.Module.Sdk/Re.Module.Sdk.csproj
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
source="${NUGET_SOURCE:-https://api.nuget.org/v3/index.json}"
key="${NUGET_API_KEY:-}"

[ -n "$key" ] || {
    printf 'publish-sdk: NUGET_API_KEY is required\n' >&2
    exit 1
}
if [ -z "$version" ]; then
    version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$sdk_project" | head -1)
fi
[ -n "$version" ] || { printf 'publish-sdk: Re.Module.Sdk has no Version\n' >&2; exit 1; }

for package in "Re.Module.Sdk.$version.nupkg" "Re.Module.Contracts.$version.nupkg" \
    "Re.Module.Testing.$version.nupkg" "Re.Module.Analyzers.$version.nupkg"; do
    [ -s "$feed/$package" ] || {
        printf 'publish-sdk: missing %s; run scripts/pack-sdk.sh %s first\n' \
            "$feed/$package" "$version" >&2
        exit 1
    }
done

dotnet nuget push "$feed/Re.Module.Sdk.$version.nupkg" \
    --source "$source" \
    --api-key "$key" \
    --skip-duplicate
dotnet nuget push "$feed/Re.Module.Contracts.$version.nupkg" \
    --source "$source" \
    --api-key "$key" \
    --skip-duplicate
dotnet nuget push "$feed/Re.Module.Testing.$version.nupkg" \
    --source "$source" \
    --api-key "$key" \
    --skip-duplicate
dotnet nuget push "$feed/Re.Module.Analyzers.$version.nupkg" \
    --source "$source" \
    --api-key "$key" \
    --skip-duplicate
printf 'published Re.Module.Sdk, Re.Module.Contracts, Re.Module.Testing and Re.Module.Analyzers %s to %s\n' \
    "$version" "$source"
