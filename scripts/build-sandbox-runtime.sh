#!/usr/bin/env bash
# Stage the one release-owned Linux x86-64 .NET runtime shared by the sandbox workers:
#   <output-directory>/host/fxr/<version>/libhostfxr.so
#   <output-directory>/shared/Microsoft.NETCore.App/<version>/
# LinuxSandboxWorkerHost sets DOTNET_ROOT to <release-root>/sandbox, so the framework-dependent
# worker apphosts in sandbox/worker and sandbox/module-worker resolve hostfxr and the framework
# from this tree.
#
# Usage: scripts/build-sandbox-runtime.sh [output-directory]
#   output-directory is the sandbox root, defaults to artifacts/sandbox-runtime/linux-x64
#   pass artifacts/rl-publish/sandbox to stage directly into a published release tree.
set -euo pipefail
cd "$(dirname "$0")/.."

while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,11p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        --)
            shift
            break
            ;;
        -*)
            printf 'build-sandbox-runtime: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            break
            ;;
    esac
done

output_directory="${1:-artifacts/sandbox-runtime/linux-x64}"
[ $# -le 1 ] || { printf 'build-sandbox-runtime: too many arguments\n' >&2; exit 2; }

os=$(uname -s)
arch=$(uname -m)
[ "$os" = Linux ] || { printf 'build-sandbox-runtime: Linux is required (found %s)\n' "$os" >&2; exit 1; }
[ "$arch" = x86_64 ] || { printf 'build-sandbox-runtime: x86_64 is required (found %s)\n' "$arch" >&2; exit 1; }
command -v dotnet >/dev/null || { printf 'build-sandbox-runtime: dotnet is required\n' >&2; exit 1; }

project=src/Re.Sandbox.Worker/Re.Sandbox.Worker.csproj
[ -f "$project" ] || { printf 'build-sandbox-runtime: worker project is missing: %s\n' "$project" >&2; exit 1; }
command -v realpath >/dev/null || { printf 'build-sandbox-runtime: realpath is required\n' >&2; exit 1; }
repo_root=$(pwd -P)
artifacts_root=$(realpath -m "$repo_root/artifacts")
output_absolute=$(realpath -m "$output_directory")
case "$output_absolute" in
    "$artifacts_root"/*) ;;
    *)
        printf 'build-sandbox-runtime: output directory must stay under %s (got %s)\n' \
            "$artifacts_root" "$output_directory" >&2
        exit 2
        ;;
esac
output_directory="$output_absolute"

msbuild_info=$(
    MSBUILDDISABLENODEREUSE=1 dotnet msbuild "$project" \
        -p:Configuration=Release \
        -getProperty:NuGetPackageRoot \
        -getItem:KnownFrameworkReference 2>/dev/null
) || msbuild_info=
runtime_version=$(
    printf '%s\n' "$msbuild_info" | awk -F'"' '
        /"Identity": "Microsoft\.NETCore\.App"/ { core = 1; next }
        /"Identity":/ { core = 0 }
        core && /"TargetFramework": "net10\.0"/ { net10 = 1; next }
        core && /"TargetFramework":/ { core = 0; net10 = 0 }
        !printed && core && net10 && /"LatestRuntimeFrameworkVersion":/ {
            print $4
            printed = 1
        }
    '
)
if [ -z "$runtime_version" ]; then
    printf 'build-sandbox-runtime: could not resolve the Microsoft.NETCore.App runtime version\n' >&2
    exit 1
fi
nuget_packages=$(
    printf '%s\n' "$msbuild_info" |
        sed -n 's/.*"NuGetPackageRoot": "\([^"]*\)".*/\1/p' | head -1
)
if [ -z "$nuget_packages" ]; then
    printf 'build-sandbox-runtime: could not resolve the NuGet package root\n' >&2
    exit 1
fi
nuget_packages="${nuget_packages%/}"

runtime_pack="$nuget_packages/microsoft.netcore.app.runtime.linux-x64/$runtime_version"
runtime_pack_lib=("$runtime_pack"/runtimes/linux-x64/lib/net*)
if [ "${#runtime_pack_lib[@]}" -ne 1 ] || [ ! -d "${runtime_pack_lib[0]}" ]; then
    printf 'build-sandbox-runtime: runtime pack Microsoft.NETCore.App %s is missing at %s\n' \
        "$runtime_version" "$runtime_pack" >&2
    printf 'build-sandbox-runtime: restore a self-contained linux-x64 publish first\n' >&2
    exit 1
fi
lib_dir="${runtime_pack_lib[0]}"
native_dir="$runtime_pack/runtimes/linux-x64/native"
if [ ! -d "$native_dir" ] || [ ! -f "$native_dir/libhostfxr.so" ]; then
    printf 'build-sandbox-runtime: runtime pack Microsoft.NETCore.App %s has no linux-x64 runtime\n' \
        "$runtime_version" >&2
    exit 1
fi

shared_dir="$output_directory/shared/Microsoft.NETCore.App/$runtime_version"
fxr_dir="$output_directory/host/fxr/$runtime_version"
rm -rf "$output_directory/shared" "$output_directory/host"
mkdir -p "$shared_dir" "$fxr_dir"
cp -a "$lib_dir"/. "$shared_dir"/
cp -a "$native_dir"/. "$shared_dir"/
mv "$shared_dir/libhostfxr.so" "$fxr_dir/libhostfxr.so"

find "$output_directory/shared" "$output_directory/host" -type f \
    \( -name '*.pdb' -o -name '*.xml' -o -name '*.cs' \) -print -quit | grep -q . && {
    printf 'build-sandbox-runtime: staged runtime contains debug symbols, docs or source files\n' >&2
    exit 1
}
find "$output_directory/shared" "$output_directory/host" -type l -print -quit | grep -q . && {
    printf 'build-sandbox-runtime: staged runtime contains a symbolic link\n' >&2
    exit 1
}
for required in \
    "$shared_dir/Microsoft.NETCore.App.deps.json" \
    "$shared_dir/Microsoft.NETCore.App.runtimeconfig.json" \
    "$shared_dir/System.Private.CoreLib.dll" \
    "$shared_dir/libcoreclr.so" \
    "$shared_dir/libhostpolicy.so" \
    "$fxr_dir/libhostfxr.so"; do
    [ -f "$required" ] || {
        printf 'build-sandbox-runtime: staged runtime is missing %s\n' "$required" >&2
        exit 1
    }
done
[ -x "$shared_dir/createdump" ] || {
    printf 'build-sandbox-runtime: staged runtime is missing executable createdump\n' >&2
    exit 1
}
printf 'sandbox shared runtime staged at %s (Microsoft.NETCore.App %s)\n' \
    "$output_directory" "$runtime_version"
