#!/usr/bin/env bash
# Pack the public module SDK into one local feed. Contracts is the thin compile surface; Sdk
# carries the host, kernel, product and UI implementations for game modules; Testing carries the
# real command-surface test host; Analyzers carries the opt-in compile-time checks. The four
# package versions must match because a module's project and tests are restored together.
#
# Usage: scripts/pack-sdk.sh [VERSION]
set -euo pipefail

cd "$(dirname "$0")/.."
version="${1:-}"
sdk_project=src/Re.Module.Sdk/Re.Module.Sdk.csproj
contracts_project=src/Re.Module.Contracts/Re.Module.Contracts.csproj
testing_project=src/Re.Module.Testing/Re.Module.Testing.csproj
analyzers_project=src/Re.Module.Analyzers/Re.Module.Analyzers.csproj
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"

if [ -z "$version" ]; then
    version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$sdk_project" | head -1)
fi
[ -n "$version" ] || { printf 'pack-sdk: Re.Module.Sdk has no Version\n' >&2; exit 1; }
for project in "$contracts_project" "$testing_project" "$analyzers_project"; do
    [ "$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$project" | head -1)" = "$version" ] || {
        printf 'pack-sdk: %s and SDK versions differ; align them before packing\n' "$project" >&2
        exit 1
    }
done

mkdir -p "$feed"
rm -f "$feed/Re.Module.Sdk.$version.nupkg" "$feed/Re.Module.Contracts.$version.nupkg" \
    "$feed/Re.Module.Testing.$version.nupkg" "$feed/Re.Module.Analyzers.$version.nupkg"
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
dotnet pack "$testing_project" \
    --configuration Release \
    --output "$feed" \
    -p:Version="$version" \
    -p:PackageVersion="$version" \
    -p:ContinuousIntegrationBuild=true \
    --nologo >/dev/null
dotnet pack "$analyzers_project" \
    --configuration Release \
    --output "$feed" \
    -p:Version="$version" \
    -p:PackageVersion="$version" \
    -p:ContinuousIntegrationBuild=true \
    --nologo >/dev/null

for package in "Re.Module.Sdk.$version.nupkg" "Re.Module.Contracts.$version.nupkg" \
    "Re.Module.Testing.$version.nupkg" "Re.Module.Analyzers.$version.nupkg"; do
    [ -s "$feed/$package" ] || {
        printf 'pack-sdk: package was not produced: %s\n' "$feed/$package" >&2
        exit 1
    }
    printf '%s\n' "$feed/$package"
done
