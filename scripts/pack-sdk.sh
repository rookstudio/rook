#!/usr/bin/env bash
# Pack the public module SDK into one local feed. Contracts is the thin compile surface; Sdk
# carries the host, kernel, product and UI implementations for game modules. The two package
# versions must match because a module's project and tests are restored together.
#
# Usage: scripts/pack-sdk.sh [VERSION]
set -euo pipefail

cd "$(dirname "$0")/.."
version="${1:-}"
sdk_project=src/Re.Module.Sdk/Re.Module.Sdk.csproj
contracts_project=src/Re.Module.Contracts/Re.Module.Contracts.csproj
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"

if [ -z "$version" ]; then
    version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$sdk_project" | head -1)
fi
[ -n "$version" ] || { printf 'pack-sdk: Re.Module.Sdk has no Version\n' >&2; exit 1; }
[ "$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$contracts_project" | head -1)" = "$version" ] || {
    printf 'pack-sdk: contracts and SDK versions differ; align them before packing\n' >&2
    exit 1
}

mkdir -p "$feed"
rm -f "$feed/Re.Module.Sdk.$version.nupkg" "$feed/Re.Module.Contracts.$version.nupkg"
dotnet pack "$sdk_project" \
    --configuration Release \
    --output "$feed" \
    -p:Version="$version" \
    -p:PackageVersion="$version" \
    -p:ContinuousIntegrationBuild=true \
    --nologo >/dev/null
dotnet pack "$contracts_project" \
    --configuration Release \
    --output "$feed" \
    -p:Version="$version" \
    -p:PackageVersion="$version" \
    -p:ContinuousIntegrationBuild=true \
    --nologo >/dev/null

for package in "Re.Module.Sdk.$version.nupkg" "Re.Module.Contracts.$version.nupkg"; do
    [ -s "$feed/$package" ] || {
        printf 'pack-sdk: package was not produced: %s\n' "$feed/$package" >&2
        exit 1
    }
    printf '%s\n' "$feed/$package"
done
