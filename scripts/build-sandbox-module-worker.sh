#!/usr/bin/env bash
# Publish the release-owned Linux x86-64 sandbox module worker and stage it where
# LinuxSandboxWorkerHost expects it: <release-root>/sandbox/module-worker/Re.Sandbox.ModuleWorker.
#
# Usage: scripts/build-sandbox-module-worker.sh [output-directory]
#   output-directory defaults to artifacts/sandbox-module-worker/linux-x64
#   pass artifacts/rl-publish/sandbox/module-worker to stage directly into a published release tree.
set -euo pipefail
cd "$(dirname "$0")/.."

while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,8p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        --)
            shift
            break
            ;;
        -*)
            printf 'build-sandbox-module-worker: unknown option %s\n' "$1" >&2
            exit 2
            ;;
        *)
            break
            ;;
    esac
done

output_directory="${1:-artifacts/sandbox-module-worker/linux-x64}"
[ $# -le 1 ] || { printf 'build-sandbox-module-worker: too many arguments\n' >&2; exit 2; }

os=$(uname -s)
arch=$(uname -m)
[ "$os" = Linux ] || { printf 'build-sandbox-module-worker: Linux is required (found %s)\n' "$os" >&2; exit 1; }
[ "$arch" = x86_64 ] || { printf 'build-sandbox-module-worker: x86_64 is required (found %s)\n' "$arch" >&2; exit 1; }
command -v dotnet >/dev/null || { printf 'build-sandbox-module-worker: dotnet is required\n' >&2; exit 1; }

project=src/Re.Sandbox.ModuleWorker/Re.Sandbox.ModuleWorker.csproj
[ -f "$project" ] || { printf 'build-sandbox-module-worker: module worker project is missing: %s\n' "$project" >&2; exit 1; }
command -v realpath >/dev/null || { printf 'build-sandbox-module-worker: realpath is required\n' >&2; exit 1; }
repo_root=$(pwd -P)
artifacts_root=$(realpath -m "$repo_root/artifacts")
output_absolute=$(realpath -m "$output_directory")
case "$output_absolute" in
    "$artifacts_root"/*) ;;
    *)
        printf 'build-sandbox-module-worker: output directory must stay under %s (got %s)\n' \
            "$artifacts_root" "$output_directory" >&2
        exit 2
        ;;
esac
output_directory="$output_absolute"

rm -rf "$output_directory"
mkdir -p "$output_directory"
MSBUILDDISABLENODEREUSE=1 dotnet publish "$project" \
    --configuration Release \
    --runtime linux-x64 \
    --self-contained true \
    --nologo \
    -p:UseSharedCompilation=false \
    -p:PublishSingleFile=false \
    -p:PublishReadyToRun=false \
    --output "$output_directory" || {
    printf 'build-sandbox-module-worker: dotnet publish failed\n' >&2
    exit 1
}

find "$output_directory" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
find "$output_directory" -type f -name '*.cs' -print -quit | grep -q . && {
    printf 'build-sandbox-module-worker: published module worker contains source files\n' >&2
    exit 1
}
find "$output_directory" -type l -print -quit | grep -q . && {
    printf 'build-sandbox-module-worker: published module worker contains a symbolic link\n' >&2
    exit 1
}
[ -x "$output_directory/Re.Sandbox.ModuleWorker" ] || {
    printf 'build-sandbox-module-worker: published module worker executable is missing or not executable\n' >&2
    exit 1
}
[ -s "$output_directory/Re.Sandbox.ModuleWorker.dll" ] || {
    printf 'build-sandbox-module-worker: published module worker assembly is missing\n' >&2
    exit 1
}
printf 'sandbox module worker staged at %s/Re.Sandbox.ModuleWorker\n' "$output_directory"
