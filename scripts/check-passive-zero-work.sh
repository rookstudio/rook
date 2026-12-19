#!/usr/bin/env bash
# Prove the Stage 1 passive CLI surfaces execute zero module code. An admissible sentinel module
# (contract 5, schema 5) is published into a temporary RL_MODULES root; its module initializer,
# static constructor and Register all write a marker and exit 97. Every passive command must
# succeed without that marker, and an explicit active command must trip it as the positive control.
#
# Usage: scripts/check-passive-zero-work.sh [--rl PATH]
set -euo pipefail
cd "$(dirname "$0")/.."

rl=${RL_BINARY:-$PWD/artifacts/rl-publish/rl}
while [ $# -gt 0 ]; do
    case "$1" in
        --rl)
            [ $# -ge 2 ] || { printf 'check-passive-zero-work: --rl needs a path\n' >&2; exit 2; }
            rl=$2
            shift 2
            ;;
        --rl=*)
            rl=${1#*=}
            shift
            ;;
        -h|--help)
            sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'
            exit 0
            ;;
        *)
            printf 'check-passive-zero-work: unknown option %s\n' "$1" >&2
            exit 2
            ;;
    esac
done

fail() {
    printf '\n\033[31mPASSIVE ZERO-WORK FAILED\033[0m — %s\n' "$1" >&2
    exit 1
}

[ -x "$rl" ] || fail "no executable rl at $rl; run scripts/package-cli.sh or the gate first"
command -v dotnet >/dev/null || fail 'dotnet is required to build the passive sentinel fixture'
command -v jq >/dev/null || fail 'jq is required'

root=$(mktemp -d "${TMPDIR:-/tmp}/rook-passive-zero-work.XXXXXX")
trap 'rm -rf "$root"' EXIT

module_root="$root/modules"
sentinel="$module_root/passive-sentinel"
home="$root/home"
marker="$root/sentinel.marker"
snapshot="$root/snapshot/completion.json"
last_out="$root/last.out"
last_err="$root/last.err"

mkdir -p "$sentinel" "$home" "$root/build"

# Publish the sentinel with the same project-reference shape a source module uses, then strip
# host-owned contract copies and debug artifacts exactly as the release module provenance step
# does: the package on disk is one module assembly plus module.json.
printf '» build passive sentinel fixture\n'
dotnet publish scripts/fixtures/passive-sentinel/module/PassiveSentinel.csproj \
    --configuration Release \
    --self-contained false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    --output "$sentinel" \
    --nologo >/dev/null || fail 'sentinel module publish failed'
[ -f "$sentinel/module.json" ] || fail 'sentinel module publish is missing module.json'
[ -f "$sentinel/Re.Module.PassiveSentinel.dll" ] || \
    fail 'sentinel module publish is missing Re.Module.PassiveSentinel.dll'
find "$sentinel" -mindepth 1 -maxdepth 1 -type f \
    ! -name module.json ! -name 'Re.Module.PassiveSentinel.dll' -delete
[ "$(find "$sentinel" -mindepth 1 -maxdepth 1 -type f | wc -l)" -eq 2 ] || \
    fail 'sentinel module directory must contain exactly module.json and its assembly'

printf '» build completion snapshot fixture\n'
snapshot_writer="$root/build/snapshot-writer"
dotnet publish scripts/fixtures/passive-sentinel/snapshot-writer/PassiveSentinelSnapshotWriter.csproj \
    --configuration Release \
    --self-contained false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    --output "$snapshot_writer" \
    --nologo >/dev/null || fail 'completion snapshot fixture publish failed'
dotnet "$snapshot_writer/PassiveSentinelSnapshotWriter.dll" "$snapshot" \
    --modules "$module_root" \
    --catalog "$root/data/rook/catalog" \
    --profile-root "$root" || \
    fail 'completion snapshot fixture could not write the snapshot'
[ -s "$snapshot" ] || fail 'completion snapshot fixture wrote no snapshot'
[ -s "$root/data/rook/catalog/v1/current.json" ] || \
    fail 'snapshot fixture wrote no catalog generation pointer'
[ ! -e "$root/config" ] && [ ! -e "$root/cache" ] && [ ! -e "$root/run" ] || \
    fail 'snapshot fixture created unrelated profile state'
data_before="$root/data.before"
find "$root/data" -type f -print0 | sort -z | xargs -0 sha256sum >"$data_before"

[ ! -e "$marker" ] || fail 'sentinel marker already exists before any command runs'

printf '» generate protected release inventory for the sentinel fixture\n'
inventory="$root/release-inventory.json"
inventory_tool="$PWD/tools/Re.ReleaseInventory/bin/Release/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || inventory_tool="$PWD/tools/Re.ReleaseInventory/bin/Debug/net10.0/Re.ReleaseInventory.dll"
[ -f "$inventory_tool" ] || fail 'release inventory generator is missing; build tools/Re.ReleaseInventory'
dotnet "$inventory_tool" build "$module_root" "passive-sentinel-check" "$(uname -m | sed 's/x86_64/linux-x64/; s/aarch64/linux-arm64/')" "$inventory" >/dev/null || \
    fail 'could not generate the sentinel release inventory'

# Run one command in an isolated profile with no inherited RL_* variables. The caller checks
# $last_out/$last_err afterwards.
passive_snapshot=false
run_passive() {
    local label=$1
    shift
    rm -f "$last_out" "$last_err"
    local -a environment=(
        env -i
        "HOME=$home"
        "PATH=/usr/bin:/bin"
        "LC_ALL=C.UTF-8"
        "XDG_DATA_HOME=$root/data"
        "XDG_CONFIG_HOME=$root/config"
        "XDG_CACHE_HOME=$root/cache"
        "XDG_RUNTIME_DIR=$root/run"
        "RL_MODULES=$module_root"
        "RL_RELEASE_INVENTORY=$inventory"
        "RL_RELEASE_ROOT=$module_root"
        "RL_PASSIVE_SENTINEL_MARKER=$marker"
    )
    if [ "$passive_snapshot" = true ]; then
        environment+=("RL_COMPLETION_SNAPSHOT=$snapshot")
    fi
    set +e
    "${environment[@]}" "$rl" "$@" >"$last_out" 2>"$last_err"
    local code=$?
    set -e
    if [ -e "$marker" ]; then
        printf 'sentinel marker:\n' >&2
        cat "$marker" >&2
        fail "passive command '$label' executed sentinel module code"
    fi
    [ "$code" -eq 0 ] || \
        fail "passive command '$label' exited $code: $(cat "$last_err")"
    [ ! -s "$last_err" ] || \
        fail "passive command '$label' wrote to stderr: $(cat "$last_err")"
}

printf '» run passive commands with admitted sentinel in RL_MODULES\n'

passive_snapshot=false
run_passive '--version' --version
grep -q '^rl ' "$last_out" || fail 'passive --version did not report the launcher identity'

run_passive '--help' --no-color --help
grep -q 'Usage' "$last_out" || fail 'passive --help did not render usage'

run_passive 'module list' --no-color module list
grep -q 'passive-sentinel' "$last_out" || \
    fail 'module list did not discover the sentinel module (fixture is not admissible)'

run_passive 'module list --details' --no-color module list --details
grep -q 'passive-sentinel' "$last_out" || \
    fail 'module list --details did not show the sentinel module'

run_passive 'module show' --no-color module show passive-sentinel
grep -q 'passive-sentinel' "$last_out" || \
    fail 'module show did not describe the sentinel module'

run_passive 'module audit' --no-color module audit
grep -q 'passive-sentinel' "$last_out" || \
    fail 'module audit did not inspect the sentinel module'

run_passive 'module schema' --no-color module schema
grep -Fq '"$schema"' "$last_out" || \
    fail 'module schema did not print the manifest schema'

run_passive 'status' --no-color status
grep -q 'unknown' "$last_out" || \
    fail 'passive status did not report the missing snapshot as unknown'

run_passive 'status --json' --no-color --json status
jq -e '.status == "Success" and .exitCode == 0' "$last_out" >/dev/null || \
    fail 'passive status --json did not return a JSON envelope'

run_passive 'cache status' --no-color cache status
[ -s "$last_out" ] || fail 'passive cache status produced no output'

run_passive 'cache status --json' --no-color --json cache status
jq -e '.status == "Success" and .exitCode == 0' "$last_out" >/dev/null || \
    fail 'passive cache status --json did not return a JSON envelope'

run_passive 'completion bash' --no-color completion bash
[ -s "$last_out" ] || fail 'passive completion bash produced no script'

passive_snapshot=true
run_passive 'completion complete' --no-color completion complete -- 'rl ec'
grep -q 'echo' "$last_out" || \
    fail 'passive completion complete did not answer from the fresh snapshot'
passive_snapshot=false

find "$root/data" -type f -print0 | sort -z | xargs -0 sha256sum >"$root/data.after"
cmp -s "$data_before" "$root/data.after" || \
    fail 'passive commands modified the seeded catalog/read-model store'
for state in "$root/config" "$root/cache" "$root/run"; do
    [ ! -e "$state" ] || \
        fail "passive commands created product state at $state"
done
[ ! -e "$marker" ] || fail 'passive commands left a sentinel marker'

printf '» positive control: explicit active startup must trip the sentinel\n'
rm -f "$marker"
set +e
env -i \
    "HOME=$home" \
    "PATH=/usr/bin:/bin" \
    "LC_ALL=C.UTF-8" \
    "XDG_DATA_HOME=$root/data" \
    "XDG_CONFIG_HOME=$root/config" \
    "XDG_CACHE_HOME=$root/cache" \
    "XDG_RUNTIME_DIR=$root/run" \
    "RL_MODULES=$module_root" \
    "RL_RELEASE_INVENTORY=$inventory" \
    "RL_RELEASE_ROOT=$module_root" \
    "RL_PASSIVE_SENTINEL_MARKER=$marker" \
    "$rl" --no-color status --refresh >"$root/active.out" 2>"$root/active.err"
active_code=$?
set -e
[ -s "$marker" ] || \
    fail "positive control did not execute the sentinel (exit $active_code): $(cat "$root/active.err")"
grep -q '^tripped ' "$marker" || fail 'positive control marker has no trip record'
[ "$active_code" -eq 97 ] || \
    fail "positive control expected sentinel exit 97, got $active_code: $(cat "$root/active.err")"
if grep -q 'tripped' "$root/active.err"; then
    fail 'positive control stderr unexpectedly carried the marker instead of the fixture'
fi

printf '\npassive zero-work check passed: passive commands left the sentinel inert; active status --refresh tripped it with exit 97\n'
