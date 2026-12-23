#!/usr/bin/env bash
# Build the self-contained Linux x64 CLI release tree and archive it. This is the packaging half of
# `gate.sh`: gate calls it after its checks, and `install-local.sh` calls it to install the current
# checkout without running the full gate. It never runs tests and never claims a release; it fails
# closed on the same layout invariants the gate enforces. The target is the gated Linux x86-64 line;
# other platforms package through their own scripts.
#
# Usage: scripts/package-cli.sh
#
# Output:
#   artifacts/rl-publish/            rl + native libs, rl-complete, enrollment.json, modules/, release-inventory.json, sdk-feed/, native/rook-sandbox, sandbox/{worker,module-worker,host,shared}
#   artifacts/rl-linux-x64.tar.gz    release archive
#   artifacts/rl-linux-x64.tar.gz.sha256
set -euo pipefail
cd "$(dirname "$0")/.."

while [ $# -gt 0 ]; do
    case "$1" in
        -h|--help)
            sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'package-cli: unknown option %s\n' "$1" >&2
            exit 2
            ;;
    esac
done

rid=linux-x64
publish_dir=artifacts/rl-publish
archive=artifacts/rl-linux-x64.tar.gz
native_libraries=(libSkiaSharp.so libe_sqlite3.so)

step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }
fail() { printf '\n\033[31mPACKAGE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }

step 'release identity'
./scripts/release.sh check || fail 'release identity is inconsistent'

# A stale Release tree can copy a contract from an earlier run. Clean both solutions, then remove
# only the RID output trees that `dotnet clean --runtime` cannot clean on every project.
step 'clean release outputs'
dotnet clean rook.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean launcher release outputs'
dotnet clean ../rook-core/rook-core.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean core release outputs'
find . ../rook-core -type d \
  \( -path "*/bin/Release/net10.0/$rid" -o -path "*/obj/Release/net10.0/$rid" \) \
  -prune -exec rm -rf {} +

step "publish rl ($rid)"
rm -rf "$publish_dir" "$archive" "$archive.sha256"
rm -f artifacts/SHA256SUMS artifacts/SHA256SUMS.sig
mkdir -p "$publish_dir/modules"
dotnet publish src/Re.Cli.App/Re.Cli.App.csproj \
  --configuration Release \
  -p:PublishProfile="$rid" \
  --output "$publish_dir" \
  --nologo || fail 'publish rl'
cp protocol/official-enrollment.json "$publish_dir/enrollment.json" || \
  fail 'could not package the official enrollment statement'
dotnet publish tools/Re.Cli.Completion/Re.Cli.Completion.csproj \
  --configuration Release \
  --runtime "$rid" \
  -p:PublishAot=true \
  -p:NuGetAudit=false \
  --output "$publish_dir" \
  --nologo || fail 'publish rl-complete'
[ -x "$publish_dir/rl" ] || fail 'published rl is missing or not executable'
[ -x "$publish_dir/rl-complete" ] || fail 'published rl-complete is missing or not executable'
for library in "${native_libraries[@]}"; do
  [ -f "$publish_dir/$library" ] || fail "published rl is missing native library $library"
done
[ -s "$publish_dir/enrollment.json" ] || fail 'publish output has no official enrollment statement'
[ "$(find "$publish_dir" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 6 ] || \
  fail 'publish output must contain rl, rl-complete, libSkiaSharp.so, libe_sqlite3.so, enrollment.json and modules/'
find "$publish_dir" -type f -name '*.pdb' -print -quit | \
  grep -q . && fail 'publish output contains debug symbols'
find "$publish_dir" -type f -name '*.cs' -print -quit | \
  grep -q . && fail 'publish output contains source files'
strings -a "$publish_dir/rl" | grep -Eq 'Re\.Sample\.[[:alnum:]_.-]+\.pdb' && \
  fail 'sample plugin assembly was bundled into rl'

step 'publish base modules'
./scripts/publish-modules.sh "$publish_dir" --rid "$rid" || fail 'publish modules'
[ ! -e "$publish_dir/modules/accounts" ] || fail 'base artifact must not contain accounts'
[ -f "$publish_dir/modules/sharing/module.json" ] || fail 'base is missing sharing'
[ -f "$publish_dir/modules/library/module.json" ] || fail 'base is missing library'
[ -f "$publish_dir/modules/library.local/module.json" ] || fail 'base is missing library.local'
[ -f "$publish_dir/modules/proton/module.json" ] || fail 'Linux base is missing proton'
for manifest in "$publish_dir"/modules/*/module.json; do
  [ "$(jq -r '.kind // "extension"' "$manifest")" = game ] && \
    fail "base artifact contains game module $manifest"
  [ "$(jq -r '.distribution // "bundled"' "$manifest")" = bundled ] || \
    fail "base artifact contains non-bundled module $manifest"
done
[ "$(find "$publish_dir/modules" -mindepth 1 -maxdepth 1 -type d | wc -l)" -eq 4 ] || \
  fail 'base artifact must contain library, library.local, sharing and proton'

step 'module provenance'
./scripts/check-module-provenance.sh "$publish_dir" || fail 'base module provenance'
./scripts/build-release-inventory.sh build "$publish_dir" "$rid" || fail 'release inventory'
./scripts/build-release-inventory.sh verify "$publish_dir" || fail 'release inventory verification'

step 'command surface seed'
seed_root=$(mktemp -d)
trap 'rm -rf "$seed_root"' EXIT
mkdir -p "$seed_root/home" "$seed_root/data" "$seed_root/config" "$seed_root/cache" "$seed_root/run"
env -u RL_MODULES -u RL_MODULE_TRUST_MODE -u RL_PROFILE -u RL_PORTABLE_ROOT \
  "HOME=$seed_root/home" \
  "XDG_DATA_HOME=$seed_root/data" \
  "XDG_CONFIG_HOME=$seed_root/config" \
  "XDG_CACHE_HOME=$seed_root/cache" \
  "XDG_RUNTIME_DIR=$seed_root/run" \
  COLUMNS=100 "$publish_dir/rl" --no-color >/dev/null || \
  fail 'could not capture the base command surface snapshot'
seed_snapshot="$seed_root/data/rook/catalog/v1/read-models/command-surface.json"
[ -s "$seed_snapshot" ] || fail 'active startup wrote no command surface snapshot'
seed_inventory="$seed_root/data/rook/catalog/v1/read-models/module-inventory.json"
[ -s "$seed_inventory" ] || fail 'active startup wrote no module inventory snapshot'
[ -s "$seed_root/data/rook/catalog/v1/current.json" ] || \
  fail 'active startup wrote no catalog generation pointer'
rm -rf "$publish_dir/catalog"
mkdir -p "$publish_dir/catalog"
cp -a "$seed_root/data/rook/catalog/v1" "$publish_dir/catalog/v1" || \
  fail 'could not stage the catalog read-model seeds'
rm -rf "$seed_root"
trap - EXIT

step 'native sandbox helper'
./scripts/build-sandbox-helper.sh "$publish_dir/native" || fail 'native sandbox helper'
[ -x "$publish_dir/native/rook-sandbox" ] || fail 'native sandbox helper is missing or not executable'

step 'sandbox shared runtime'
./scripts/build-sandbox-runtime.sh "$publish_dir/sandbox" || fail 'sandbox shared runtime'

step 'sandbox worker bootstrap'
./scripts/build-sandbox-worker.sh "$publish_dir/sandbox/worker" || fail 'sandbox worker bootstrap'
[ -x "$publish_dir/sandbox/worker/Re.Sandbox.Worker" ] || \
  fail 'sandbox worker executable is missing or not executable'
[ ! -L "$publish_dir/sandbox/worker/Re.Sandbox.Worker" ] || \
  fail 'sandbox worker executable must not be a symbolic link'
[ -s "$publish_dir/sandbox/worker/Re.Sandbox.Worker.dll" ] || \
  fail 'sandbox worker assembly is missing'

step 'sandbox module worker bootstrap'
./scripts/build-sandbox-module-worker.sh "$publish_dir/sandbox/module-worker" || \
  fail 'sandbox module worker bootstrap'
[ -x "$publish_dir/sandbox/module-worker/Re.Sandbox.ModuleWorker" ] || \
  fail 'sandbox module worker executable is missing or not executable'
[ ! -L "$publish_dir/sandbox/module-worker/Re.Sandbox.ModuleWorker" ] || \
  fail 'sandbox module worker executable must not be a symbolic link'
[ -s "$publish_dir/sandbox/module-worker/Re.Sandbox.ModuleWorker.dll" ] || \
  fail 'sandbox module worker assembly is missing'

step 'sandbox runtime layout'
runtime_versions=("$publish_dir"/sandbox/shared/Microsoft.NETCore.App/*)
[ "${#runtime_versions[@]}" -eq 1 ] && [ -d "${runtime_versions[0]}" ] || \
  fail 'sandbox shared runtime must contain exactly one Microsoft.NETCore.App version'
sandbox_runtime_version=$(basename "${runtime_versions[0]}")
for required in \
  "$publish_dir/sandbox/host/fxr/$sandbox_runtime_version/libhostfxr.so" \
  "${runtime_versions[0]}/Microsoft.NETCore.App.deps.json" \
  "${runtime_versions[0]}/Microsoft.NETCore.App.runtimeconfig.json" \
  "${runtime_versions[0]}/System.Private.CoreLib.dll" \
  "${runtime_versions[0]}/libcoreclr.so" \
  "${runtime_versions[0]}/libhostpolicy.so"; do
  [ -f "$required" ] || fail "sandbox shared runtime is missing $required"
done
for runtimeconfig in \
  "$publish_dir/sandbox/worker/Re.Sandbox.Worker.runtimeconfig.json" \
  "$publish_dir/sandbox/module-worker/Re.Sandbox.ModuleWorker.runtimeconfig.json"; do
  [ -s "$runtimeconfig" ] || \
    fail "sandbox worker runtimeconfig is missing: $runtimeconfig"
  grep -Fq "\"version\": \"$sandbox_runtime_version\"" "$runtimeconfig" || \
    fail "sandbox worker runtimeconfig does not match shared runtime $sandbox_runtime_version: $runtimeconfig"
done
for worker_dir in "$publish_dir/sandbox/worker" "$publish_dir/sandbox/module-worker"; do
  [ ! -e "$worker_dir/libcoreclr.so" ] || \
    fail 'sandbox worker must not bundle a duplicate private runtime'
done
find "$publish_dir/sandbox" -type f \
  \( -name '*.pdb' -o -name '*.xml' -o -name '*.cs' \) -print -quit | grep -q . && \
  fail 'sandbox publish contains debug symbols, docs or source files'
find "$publish_dir/sandbox" -type l -print -quit | grep -q . && \
  fail 'sandbox publish contains a symbolic link'

step 'public SDK package build'
./scripts/pack-sdk.sh || fail 'public SDK packages did not build'
sdk_version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
  src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -1)
[ -n "$sdk_version" ] || fail 'Re.Module.Sdk has no version'
mkdir -p "$publish_dir/sdk-feed"
for package in Re.Module.Contracts Re.Module.Sdk Re.Module.Testing Re.Module.Analyzers; do
  cp "artifacts/sdk-feed/$package.$sdk_version.nupkg" "$publish_dir/sdk-feed/" || \
    fail "release sdk-feed is missing $package.$sdk_version"
done
[ -s "$publish_dir/enrollment.json" ] || fail 'publish output lost the official enrollment statement'
[ "$(find "$publish_dir" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 11 ] || \
  fail 'publish output must contain rl, rl-complete, libSkiaSharp.so, libe_sqlite3.so, enrollment.json, modules/, release-inventory.json, sdk-feed/, native/, sandbox/ and catalog/'

step 'archive'
# A module publish can leave MSBuild copy/hardlink work settling for a moment after the command
# returns. Archive the completed tree, and retry once if a stable tree was not yet observable.
tar_args=(--sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner)
release_entries=(rl rl-complete "${native_libraries[@]}" enrollment.json modules release-inventory.json sdk-feed native sandbox catalog)
if ! tar "${tar_args[@]}" -C "$publish_dir" -czf "$archive" "${release_entries[@]}"; then
  sleep 1
  tar "${tar_args[@]}" -C "$publish_dir" -czf "$archive" "${release_entries[@]}" \
    || fail 'archive rl, rl-complete, native libraries, enrollment.json, modules, release-inventory.json, sdk-feed, native helper, sandbox worker and catalog seed'
fi
sha256sum "$archive" >"$archive.sha256" || fail 'checksum the archive'
[ -s "$archive.sha256" ] || fail 'archive checksum is empty'

printf '\npackaged %s\n' "$archive"
printf 'checksum %s\n' "$archive.sha256"
printf 'install with: scripts/install.sh %s\n' "$archive"
