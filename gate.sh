#!/usr/bin/env bash
# The single authority on whether the app is green. Run it before every push and after every slice;
# CI, when a remote exists, runs exactly this and nothing of its own.
#
# It gates the SDK first: the app consumes rook-core by project reference, so a green app over a
# red core measures nothing. Pass --app-only to skip that (for iterating on the app alone; the full
# gate is what counts before a push).
#
# What it holds that `dotnet test` alone does not: the SKIP COUNT against a recorded baseline, in
# BOTH directions. A new skip means a promise was parked without a decision; a vanished skip means a
# parked promise was deleted rather than kept, which is the one edit the invariant files forbid.
# Changing the baseline is therefore a commit, reviewable on its own.
#
# It also holds the PER-ASSEMBLY TEST BASELINE in tests/test-baseline.txt: each assembly records
# passed+skipped, and the gate fails when an assembly's total drops. Deleting tests to make a red
# suite green therefore cannot pass silently; regenerate the file deliberately with
# scripts/update-test-baseline.sh and review it as its own commit.
set -euo pipefail

# Node reuse leaves nproc-1 MSBuild workers resident for 15 minutes after every build. In a
# gate loop that is unbounded: 30 builds ~ 350 workers ~ 30 GB, enough to OOM a 62 GB box.
export MSBUILDDISABLENODEREUSE=1

cd "$(dirname "$0")"

# The app gate also invokes the SDK gate. Hold one workspace lock across both so a concurrent
# repository gate cannot rewrite the shared obj/bin between the two builds.
if [ -z "${ROOK_BUILD_LOCK_HELD:-}" ] && [ -x workspace/with-build-lock.sh ]; then
    exec workspace/with-build-lock.sh "$0" "$@"
fi

# Deliberate, not incidental: raise it only together with the Skip that justifies it, and lower it
# only when the mechanism arrived and the test turned green on its own. The eleven invariants live in
# this suite (Re.Host.Tests/KernelInvariants.cs), which is why a silent skip here is the most
# expensive one in the project.
EXPECTED_SKIPS=0
TEST_BASELINE=tests/test-baseline.txt
BUILD_STAMP=artifacts/BUILD-STAMP

fail() { printf '\n\033[31mGATE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }
enforce_skip_baseline() {
    [ "$1" -eq "$2" ] || fail \
      "skip count is $1, baseline is $2. A new skip needs a recorded reason; a
      missing one needs proof the mechanism arrived. Change EXPECTED_SKIPS in its own commit."
}

# A release claim must carry its provenance. This dev gate deliberately accepts a dirty tree, but
# the stamp records it, so a local build can never be mistaken for a release cut from a commit.
# RL_MODULES and HOME are recorded because they leak the caller's environment into module discovery
# and durable storage: the hermetic smoke below scrubs them for the published binary, but the gate
# itself still inherits them.
write_build_stamp() {
    local commit core_commit respect_commit status dirty rl_modules home archive_sha
    commit=$(git rev-parse HEAD 2>/dev/null || true)
    commit=${commit:-unknown}
    core_commit=$(git -C ../rook-core rev-parse HEAD 2>/dev/null || true)
    core_commit=${core_commit:-unknown}
    respect_commit=$(git -C "${RespectRoot:-../Respect.CommandLine}" rev-parse HEAD 2>/dev/null || true)
    respect_commit=${respect_commit:-unknown}
    status=$(git status --porcelain 2>/dev/null || true)
    if [ -n "$status" ]; then dirty=yes; else dirty=no; fi
    if [ -n "${RL_MODULES+x}" ]; then rl_modules=inherited; else rl_modules=unset; fi
    if [ -n "${HOME+x}" ]; then home=inherited; else home=unset; fi
    if [ -f "$archive" ]; then
        archive_sha=$(sha256sum "$archive" | cut -d' ' -f1)
    else
        archive_sha=absent
    fi

    mkdir -p artifacts
    {
        printf 'commit=%s\n' "$commit"
        printf 'core_commit=%s\n' "$core_commit"
        printf 'respect_commit=%s\n' "$respect_commit"
        printf 'worktree_dirty=%s\n' "$dirty"
        printf 'rl_modules=%s\n' "$rl_modules"
        printf 'home=%s\n' "$home"
        printf 'tests_passed=%s\n' "$passed"
        printf 'tests_skipped=%s\n' "$skipped"
        printf 'archive_sha256=%s\n' "$archive_sha"
    } >"$BUILD_STAMP"

    if [ "$dirty" = yes ]; then
        printf '\n\033[33mwarning\033[0m — worktree is dirty; %s stamps commit %s as a dev build, not a release\n' \
          "$BUILD_STAMP" "$commit" >&2
    fi
    printf 'build stamp: %s (commit %s, dirty %s, %s passed + %s skipped)\n' \
      "$BUILD_STAMP" "$commit" "$dirty" "$passed" "$skipped"
}

# Exists and carries provenance. A stamp that cannot name its commit is not a stamp; the gate must
# fail rather than let a release be claimed from an anonymous build.
verify_build_stamp() {
    local stamp=${1:-$BUILD_STAMP}
    [ -f "$stamp" ] || fail "BUILD-STAMP is missing at $stamp after publish"
    grep -q '^commit=' "$stamp" || \
      fail "BUILD-STAMP at $stamp has no commit= provenance line"
    grep -q '^core_commit=' "$stamp" || \
      fail "BUILD-STAMP at $stamp has no core_commit= provenance line"
    grep -q '^respect_commit=' "$stamp" || \
      fail "BUILD-STAMP at $stamp has no respect_commit= provenance line"
}

# Compare the current per-assembly totals with the checked-in baseline. Both sides are
# passed+skipped. A missing assembly counts as zero, so deleting a project is also a drop.
# Prints the offending assemblies and returns non-zero; `--probe-test-baseline` reuses it.
compare_test_baseline() {
    actual_file=$1
    baseline_file=$2
    dropped=0
    while IFS= read -r line || [ -n "$line" ]; do
        case "$line" in ''|'#'*) continue ;; esac
        assembly=${line%%=*}
        counts=${line#*=}
        case "$counts" in
            *+*) ;;
            *) fail "test baseline entry is not passed+skipped: $line" ;;
        esac
        expected=$(( ${counts%%+*} + ${counts##*+} ))
        current_counts=$(awk -F= -v assembly="$assembly" \
          '$1 == assembly { print $2 }' "$actual_file")
        current_counts=${current_counts:-0+0}
        case "$current_counts" in
            *+*) current=$(( ${current_counts%%+*} + ${current_counts##*+} )) ;;
            *) current=$current_counts ;;
        esac
        if [ "$current" -lt "$expected" ]; then
            printf '  %s total dropped: %s now, %s baselined\n' \
              "$assembly" "$current" "$expected" >&2
            dropped=1
        fi
    done <"$baseline_file"
    return "$dropped"
}

case "${1:-}" in
    --app-only)
        app_only=true
        ;;
    --probe-skip-baseline)
        if (enforce_skip_baseline 0 1) >/dev/null 2>&1; then
            fail 'skip-baseline self-check accepted unequal counts'
        fi
        printf 'skip-baseline self-check rejected unequal counts\n'
        exit 0
        ;;
    --probe-build-stamp)
        probe_dir=$(mktemp -d)
        trap 'rm -rf "$probe_dir"' EXIT
        printf 'worktree_dirty=no\n' >"$probe_dir/BUILD-STAMP"
        if (verify_build_stamp "$probe_dir/BUILD-STAMP") >/dev/null 2>&1; then
            fail 'build-stamp self-check accepted a stamp without commit='
        fi
        printf 'commit=deadbeef\nworktree_dirty=no\n' >"$probe_dir/BUILD-STAMP"
        if (verify_build_stamp "$probe_dir/BUILD-STAMP") >/dev/null 2>&1; then
            fail 'build-stamp self-check accepted a stamp without core_commit='
        fi
        printf 'commit=deadbeef\ncore_commit=deadbeef\nrespect_commit=deadbeef\nworktree_dirty=no\n' \
            >"$probe_dir/BUILD-STAMP"
        (verify_build_stamp "$probe_dir/BUILD-STAMP") >/dev/null 2>&1 || \
            fail 'build-stamp self-check rejected a stamp with full provenance'
        printf 'build-stamp self-check rejected a stamp without core_commit= and accepted full provenance\n'
        exit 0
        ;;
    --probe-test-baseline)
        probe_dir=$(mktemp -d)
        trap 'rm -rf "$probe_dir"' EXIT
        printf 'Sample.Tests=10+0\n' >"$probe_dir/baseline"
        printf 'Sample.Tests=10\n' >"$probe_dir/actual"
        if ! (compare_test_baseline "$probe_dir/actual" "$probe_dir/baseline") \
          >/dev/null 2>&1; then
            fail 'test-baseline self-check rejected an unchanged count'
        fi
        printf 'Sample.Tests=9\n' >"$probe_dir/actual"
        if (compare_test_baseline "$probe_dir/actual" "$probe_dir/baseline") \
          >/dev/null 2>&1; then
            fail 'test-baseline self-check accepted a dropped count'
        fi
        printf 'test-baseline self-check accepted an unchanged count and rejected a dropped count\n'
        exit 0
        ;;
    '')
        ;;
    *)
        fail "unknown gate option: $1"
        ;;
esac

if [ "${app_only:-false}" != true ]; then
    [ -x ../rook-core/gate.sh ] || fail 'rook-core gate is missing or not executable'
    step 'gating the SDK first (rook-core)'
    ../rook-core/gate.sh || fail 'rook-core is red; the app cannot be green over it'
fi

step 'release identity'
./scripts/release.sh check || fail 'release identity is inconsistent'

step 'trust anchors'
./scripts/check-trust-anchors.sh || fail 'embedded update anchors disagree'

step 'architecture'
./scripts/check-architecture.sh || fail 'architecture boundary violated'

step 'english-only content'
# A rule about prose is the easiest rule to forget, so it is mechanical: no Cyrillic in a tracked
# file. Other non-ASCII is deliberate and stays — this script prints » and some docs quote
# section names. Binary assets are skipped: an icon can contain any byte sequence.
if git rev-parse --git-dir >/dev/null 2>&1; then
    # `xargs` returns non-zero when any grep finds nothing, which is almost every file; capturing
    # that status in an `if` would disable the check. Collect first, decide on the collected list.
    offenders=$(git ls-files -z | xargs -0 grep -IlP '[\x{0400}-\x{04FF}]' 2>/dev/null || true)
    if [ -n "$offenders" ]; then
        fail "Cyrillic in tracked files (repository content is English):
$offenders"
    fi
else
    printf '  not a git repository — content check skipped\n'
fi

step 'contract fingerprints'
# The SDK baselines regenerate when RL_UPDATE_SDK_API_BASELINE is set; a gate must never rewrite
# the evidence it verifies by inheriting it from the caller's shell.
[ -z "${RL_UPDATE_SDK_API_BASELINE:-}${UPDATE_API_APPROVALS:-}" ] || fail \
  'a baseline-update variable is set. Regenerate deliberately, record the change with
  scripts/contracts.sh update, then unset the variable before running the gate.'
[ -f contracts.lock.json ] || fail 'contracts.lock.json is missing'
./scripts/contracts.sh verify || fail 'an approved public surface does not match its recorded lock'

step 'build (warnings are errors)'
dotnet build --nologo || fail 'build'

step 'SDK package consumer'
./scripts/check-sdk-consumer.sh || fail 'SDK package is not self-contained'

step 'desktop payload contract'
./scripts/check-gui-payloads.sh || fail 'the generated GUI payload contract is out of date'

if command -v flutter >/dev/null 2>&1; then
    step 'desktop analyze and unit tests'
    (cd apps/desktop && flutter analyze && flutter test) || fail 'desktop tests'

    step 'desktop daemon integration'
    ./scripts/check-desktop-daemon.sh || fail 'desktop transport contract'
else
    printf '\ndesktop checks skipped: flutter is not installed on this host\n'
fi

step 'test'
log=$(mktemp)
trap 'rm -f "$log" "${actual_totals:-}"' EXIT
# One project at a time: the crash harness, Skia and the full acceptance suite together exceed
# the memory available to a constrained CI box; serial execution keeps the gate deterministic.
dotnet test --nologo --no-build -m:1 2>&1 | tee "$log" || fail 'tests'

# One summary line per test assembly: "Failed: 0, Passed: 19, Skipped: 0, Total: 19".
# `|| true` on purpose: a missing summary must reach the explicit check below with its own message,
# not die on `set -e` with none.
sum() { grep -oE "$1: *[0-9]+" "$log" | grep -oE '[0-9]+' | paste -sd+ - | bc || true; }
skipped=$(sum Skipped)
passed=$(sum Passed)
[ -n "$skipped" ] && [ -n "$passed" ] ||
  fail 'no test summary found — the runner changed its output, so this script must be fixed rather
  than trusted: a gate that cannot read the result must never report green'

step "result: ${passed} passed, ${skipped} skipped (baseline ${EXPECTED_SKIPS})"
enforce_skip_baseline "$skipped" "$EXPECTED_SKIPS"

step 'per-assembly test baseline'
[ -f "$TEST_BASELINE" ] || \
  fail "missing $TEST_BASELINE — generate it with scripts/update-test-baseline.sh"
actual_totals=$(mktemp)
awk -f scripts/test-baseline.awk "$log" >"$actual_totals"
[ -s "$actual_totals" ] || \
  fail 'could not read per-assembly test totals from the runner output'
compare_test_baseline "$actual_totals" "$TEST_BASELINE" || \
  fail "an assembly's test total dropped below $TEST_BASELINE. Restore the tests, or change the
  baseline deliberately with scripts/update-test-baseline.sh in its own commit."
rm -f "$actual_totals"
printf 'test baseline holds for %s assemblies\n' "$(grep -vc '^#\|^$' "$TEST_BASELINE")"

step 'daemon tests'
cargo test --locked --manifest-path daemon/Cargo.toml --quiet || fail 'daemon tests'

# Every assembly carries the same fixed 1.0.0 identity. Clean both solutions before the release
# publish so no stale copied contract or incremental output can disagree with it.
step 'clean release outputs'
dotnet clean rook.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean launcher release outputs'
dotnet clean ../rook-core/rook-core.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean core release outputs'
# `dotnet clean --runtime` needs a RID-specific restore that not every project declares. Remove
# only the RID release output trees; the next publish restores them at the fixed 1.0.0 identity.
find . ../rook-core -type d \
  \( -path '*/bin/Release/net10.0/linux-x64' -o -path '*/obj/Release/net10.0/linux-x64' \) \
  -prune -exec rm -rf {} +

step 'publish rl (self-contained single-file linux-x64)'
publish_dir=artifacts/rl-publish
archive=artifacts/rl-linux-x64.tar.gz
rm -rf "$publish_dir" "$archive" "$archive.sha256"
rm -f artifacts/SHA256SUMS artifacts/SHA256SUMS.sig
mkdir -p "$publish_dir/modules"
dotnet publish src/Re.Cli.App/Re.Cli.App.csproj \
  --configuration Release \
  -p:PublishProfile=linux-x64 \
  --output "$publish_dir" \
  --nologo || fail 'publish rl'
dotnet publish tools/Re.Cli.Completion/Re.Cli.Completion.csproj \
  --configuration Release \
  --runtime linux-x64 \
  -p:PublishAot=true \
  -p:NuGetAudit=false \
  --output "$publish_dir" \
  --nologo || fail 'publish rl-complete'
[ -x "$publish_dir/rl" ] || fail 'published rl is missing or not executable'
[ -x "$publish_dir/rl-complete" ] || fail 'published rl-complete is missing or not executable'
[ "$(find "$publish_dir" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 3 ] || \
  fail 'publish output must contain rl, rl-complete and modules/'
find "$publish_dir" -type f -name '*.pdb' -print -quit | \
  grep -q . && fail 'publish output contains debug symbols'
find "$publish_dir" -type f -name '*.cs' -print -quit | \
  grep -q . && fail 'publish output contains source files'
strings -a "$publish_dir/rl" | grep -Eq 'Re\.Sample\.[[:alnum:]_.-]+\.pdb' && \
  fail 'sample plugin assembly was bundled into rl'

step 'publish base modules'
./scripts/publish-modules.sh "$publish_dir" || fail 'publish modules'
[ -f "$publish_dir/modules/accounts/module.json" ] || fail 'base is missing accounts'
[ -f "$publish_dir/modules/sharing/module.json" ] || fail 'base is missing sharing'
[ -f "$publish_dir/modules/library/module.json" ] || fail 'base is missing library'
[ -f "$publish_dir/modules/library.local/module.json" ] || fail 'base is missing library.local'
for manifest in "$publish_dir"/modules/*/module.json; do
  [ "$(jq -r '.kind // "extension"' "$manifest")" = game ] && \
    fail "base artifact contains game module $manifest"
done
[ "$(find "$publish_dir/modules" -mindepth 1 -maxdepth 1 -type d | wc -l)" -eq 4 ] || \
  fail 'base artifact must contain accounts, sharing, library and library.local'

step 'module provenance'
./scripts/check-module-provenance.sh "$publish_dir" || fail 'base module provenance'

step 'public SDK package build'
./scripts/pack-sdk.sh || fail 'public SDK packages did not build'
./scripts/check-testing-package.sh || fail 'the module test-host package did not work outside the checkout'
./scripts/check-analyzer-package.sh || fail 'the module analyzer package did not work outside the checkout'
sdk_version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
  src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -1)
[ -n "$sdk_version" ] || fail 'Re.Module.Sdk has no version'
mkdir -p "$publish_dir/sdk-feed"
for package in Re.Module.Contracts Re.Module.Sdk Re.Module.Testing Re.Module.Analyzers; do
  cp "artifacts/sdk-feed/$package.$sdk_version.nupkg" "$publish_dir/sdk-feed/" || \
    fail "release sdk-feed is missing $package.$sdk_version"
done
[ "$(find "$publish_dir" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 4 ] || \
  fail 'publish output must contain rl, rl-complete, modules/ and sdk-feed/'
# A module publish can leave MSBuild copy/hardlink work settling for a moment after
# the command returns. Archive the completed tree, and retry once if a stable tree was
# not yet observable; a second failure is real and remains fatal.
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$publish_dir" -czf "$archive" rl rl-complete modules sdk-feed && archived=true || archived=false
if [ "$archived" != true ]; then
  sleep 1
  tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
    -C "$publish_dir" -czf "$archive" rl rl-complete modules sdk-feed || fail 'archive rl, rl-complete, modules and sdk-feed'
fi
sha256sum "$archive" >"$archive.sha256" || fail 'checksum the archive'
[ -s "$archive.sha256" ] || fail 'archive checksum is empty'

step 'smoke published rl'
# A self-contained startup can extract and JIT for several seconds on a loaded machine.
# The cap catches a hang; it is not a performance budget for the artifact.
smoke_timeout=${RL_SMOKE_TIMEOUT:-60}
smoke_root=$(mktemp -d)
mkdir -p "$smoke_root/home" "$smoke_root/data" "$smoke_root/config" \
  "$smoke_root/cache" "$smoke_root/runtime" "$smoke_root/bundle" "$smoke_root/artifact"
trap 'rm -f "$log" "${actual_totals:-}"; rm -rf "$smoke_root"' EXIT
tar -C "$smoke_root/artifact" -xzf "$archive" || fail 'extract rl artifact'
[ -x "$smoke_root/artifact/rl" ] || fail 'archived rl lost its executable mode'
[ -x "$smoke_root/artifact/rl-complete" ] || fail 'archived rl-complete lost its executable mode'
[ "$(find "$smoke_root/artifact" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 4 ] || \
  fail 'the archive must contain rl, rl-complete, modules/ and sdk-feed/'
[ -s "$smoke_root/artifact/sdk-feed/Re.Module.Contracts.$sdk_version.nupkg" ] || \
  fail 'the archive is missing its bundled SDK feed'
[ -s "$smoke_root/artifact/sdk-feed/Re.Module.Analyzers.$sdk_version.nupkg" ] || \
  fail 'the archive is missing the bundled module analyzer package'
[ -f "$smoke_root/artifact/modules/accounts/module.json" ] || \
  fail 'the archive is missing the accounts module manifest'
[ ! -e "$smoke_root/artifact/modules/accounts.microsoft" ] || \
  fail 'the base archive must not bundle the Microsoft provider'
[ ! -e "$smoke_root/artifact/modules/accounts.elyby" ] || \
  fail 'the base archive must not bundle the Ely.by provider'
[ -f "$smoke_root/artifact/modules/sharing/module.json" ] || \
  fail 'the archive is missing the sharing module manifest'
[ -f "$smoke_root/artifact/modules/library/module.json" ] || \
  fail 'the archive is missing the library module manifest'
[ -f "$smoke_root/artifact/modules/library.local/module.json" ] || \
  fail 'the archive is missing the library.local module manifest'
[ ! -e "$smoke_root/artifact/modules/minecraft" ] || \
  fail 'the base archive must not contain a game module'
smoke_env=(
    "HOME=$smoke_root/home"
    "XDG_DATA_HOME=$smoke_root/data"
    "XDG_CONFIG_HOME=$smoke_root/config"
    "XDG_CACHE_HOME=$smoke_root/cache"
    "XDG_RUNTIME_DIR=$smoke_root/runtime"
    "DOTNET_BUNDLE_EXTRACT_BASE_DIR=$smoke_root/bundle"
    'RL_MODULES='
    'DOTNET_ROOT=/nonexistent'
    'DOTNET_ROOT_X64=/nonexistent'
    'DOTNET_MULTILEVEL_LOOKUP=0'
    'DBUS_SESSION_BUS_ADDRESS=unix:path=/nonexistent'
    'RELIB_MICROSOFT_CLIENT_ID='
)
version=$(timeout "$smoke_timeout" env "${smoke_env[@]}" "$smoke_root/artifact/rl" --root "$smoke_root/unused-profile" --version) || \
  fail 'archived rl did not report its version without an installed .NET runtime'
[[ "$version" == "rl "* && ! -e "$smoke_root/unused-profile" ]] || \
  fail 'archived rl version returned unexpected output or opened a profile'
version_json=$(env "${smoke_env[@]}" "$smoke_root/artifact/rl" --version --json) || \
  fail 'archived rl did not return version in JSON'
jq -e --arg version "${version#rl }" '.exitCode == 0 and .data.version == $version' \
  <<<"$version_json" >/dev/null || fail 'archived rl version changed its JSON envelope'
help=$(timeout "$smoke_timeout" env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color --help) || \
  fail 'archived rl help required a runtime service, network, or system .NET'
[[ "$help" == *'Usage'* && "$help" == *'Launcher commands'* && "$help" == *'rl module --help'* ]] || \
  fail 'archived rl returned unexpected help output'
[[ "$help" == *'account'* && "$help" == *'share'* && "$help" == *'library'* ]] || \
  fail 'archived rl did not load its platform modules'
module_listing=$(env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color module list) || \
  fail 'module list failed after loading the base modules'
[[ "$module_listing" == *'accounts'* && "$module_listing" == *'sharing'* && \
   "$module_listing" == *'library'* && "$module_listing" == *'library.local'* ]] || \
  fail 'base module list is missing accounts, sharing, library or library.local'
home=$(timeout "$smoke_timeout" env "${smoke_env[@]}" COLUMNS=80 "$smoke_root/artifact/rl" --no-color) || \
  fail 'archived rl could not open the launcher home'
[[ "$home" == *"Rook Launcher  ${version#rl }"* && "$home" == *'No game shortcuts'* && \
   "$home" == *'4 loaded'* && "$home" == *'rl module registry list'* ]] || \
  fail 'archived rl home lost the release identity, library or first action'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color journal show >/dev/null || \
  fail 'archived rl could not cold-extract and open its native SQLite journal'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" account login offline --name SmokeUser \
  >/dev/null || fail 'archived rl could not create an offline account through its account module'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" account list | grep -q 'SmokeUser' || \
  fail 'archived rl did not persist the offline account'

step 'daemon attach ownership'
./scripts/check-daemon-attach.sh "$smoke_root/artifact/rl" || fail 'daemon attach ownership'

step 'daemon module hot reload'
./scripts/check-daemon-hot-reload.sh "$smoke_root/artifact/rl" || fail 'daemon module hot reload'

step 'fresh module template'
./scripts/check-module-template.sh || fail 'module template is not loadable'

step 'registry source gate'
./scripts/check-registry-source.sh || fail 'registry package publication gate is not enforced'

step 'package-only SDK template'
./scripts/check-sdk-template.sh || fail 'SDK package scaffold is not loadable'

step 'linux package lifecycle'
./scripts/check-linux-package.sh "$archive" || fail 'linux package lifecycle'

step 'release signing rotation'
./scripts/check-release-signing.sh || fail 'release signing rotation'
./scripts/check-nuget-approval.sh || fail 'NuGet publish approval gate is missing'
./scripts/check-release-custody.sh || fail 'release custody policy is missing'

step 'module signature payload'
./scripts/check-module-signing.sh || fail 'module signature payload'

step 'signed release update'
./scripts/check-release-update.sh "$archive" || fail 'signed release update'

step 'desktop package'
if command -v flutter >/dev/null 2>&1; then
  ./scripts/check-desktop-package.sh --build || fail 'desktop package check'
else
  printf 'desktop package skipped: flutter is not installed on this host\n'
fi

# Stamped after every archive-writing step and before the sums that describe them: the commit,
# dirty flag, environment and archive digest travel together, and release checksums sign exactly
# this build.
step 'build stamp'
write_build_stamp
verify_build_stamp

# Runs after every step that can write a release archive, so the sums describe exactly what this
# run published. Signing is opt-in: a normal gate must never need the private release key.
step 'release checksums'
./scripts/release-checksums.sh artifacts || fail 'release checksums'
release_key="${RL_UPDATE_SIGNING_KEY:-}"
if [ -n "$release_key" ]; then
  ./scripts/sign-release.sh artifacts "$release_key" || fail 'sign release checksums'
else
  printf 'release checksums left unsigned: RL_UPDATE_SIGNING_KEY is not set\n'
fi

printf '\n\033[32mGATE GREEN\033[0m — launcher: %s passed, %s skipped; rl published and smoked\n' \
  "$passed" "$skipped"
