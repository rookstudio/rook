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
schema_file=protocol/module.schema.json

[ -s "$schema_file" ] || {
    printf 'pack-sdk: %s is missing; the SDK would ship without the module schema\n' "$schema_file" >&2
    exit 1
}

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

cp "$schema_file" "$feed/module.schema.json"
[ -s "$feed/module.schema.json" ] || {
    printf 'pack-sdk: schema copy was not written: %s\n' "$feed/module.schema.json" >&2
    exit 1
}
python3 - "$feed/Re.Module.Sdk.$version.nupkg" <<'PY'
import sys, zipfile

path = sys.argv[1]
with zipfile.ZipFile(path) as archive:
    names = archive.namelist()
if "contentFiles/any/any/module.schema.json" not in names:
    print(f"pack-sdk: {path} is missing contentFiles/any/any/module.schema.json", file=sys.stderr)
    raise SystemExit(1)
PY

for package in "Re.Module.Sdk.$version.nupkg" "Re.Module.Contracts.$version.nupkg" \
    "Re.Module.Testing.$version.nupkg" "Re.Module.Analyzers.$version.nupkg"; do
    [ -s "$feed/$package" ] || {
        printf 'pack-sdk: package was not produced: %s\n' "$feed/$package" >&2
        exit 1
    }
    printf '%s\n' "$feed/$package"
done
