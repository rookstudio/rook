#!/usr/bin/env bash
# The single authority on whether the app is green. Run it before every push and after every slice;
# CI, when a remote exists, runs exactly this and nothing of its own.
#
# It gates the SDK first: the app consumes launcher-core by project reference, so a green app over a
# red core measures nothing. Pass --app-only to skip that (for iterating on the app alone; the full
# gate is what counts before a push).
#
# What it holds that `dotnet test` alone does not: the SKIP COUNT against a recorded baseline, in
# BOTH directions. A new skip means a promise was parked without a decision; a vanished skip means a
# parked promise was deleted rather than kept, which is the one edit the invariant files forbid.
# Changing the baseline is therefore a commit, reviewable on its own.
set -euo pipefail

# Node reuse leaves nproc-1 MSBuild workers resident for 15 minutes after every build. In a
# gate loop that is unbounded: 30 builds ~ 350 workers ~ 30 GB, enough to OOM a 62 GB box.
export MSBUILDDISABLENODEREUSE=1

cd "$(dirname "$0")"

# Deliberate, not incidental: raise it only together with the Skip that justifies it, and lower it
# only when the mechanism arrived and the test turned green on its own. The ten invariants live in
# this suite (Re.Host.Tests/KernelInvariants.cs), which is why a silent skip here is the most
# expensive one in the project.
EXPECTED_SKIPS=0

fail() { printf '\n\033[31mGATE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n\033[1m» %s\033[0m\n' "$1"; }
enforce_skip_baseline() {
    [ "$1" -eq "$2" ] || fail \
      "skip count is $1, baseline is $2. A new skip needs a recorded reason; a
      missing one needs proof the mechanism arrived. Change EXPECTED_SKIPS in its own commit."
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
    '')
        ;;
    *)
        fail "unknown gate option: $1"
        ;;
esac

if [ "${app_only:-false}" != true ]; then
    [ -x ../launcher-core/gate.sh ] || fail 'launcher-core gate is missing or not executable'
    step 'gating the SDK first (launcher-core)'
    ../launcher-core/gate.sh || fail 'launcher-core is red; the app cannot be green over it'
fi

step 'english-only content'
# A rule about prose is the easiest rule to forget, so it is mechanical: no Cyrillic in a tracked
# file. Other non-ASCII is deliberate and stays — this script prints » and the docs quote §7.1.
if git rev-parse --git-dir >/dev/null 2>&1; then
    if offenders=$(git ls-files -z | xargs -0 grep -lP '[\x{0400}-\x{04FF}]' 2>/dev/null) &&
       [ -n "$offenders" ]; then
        fail "Cyrillic in tracked files (repository content is English):
$offenders"
    fi
else
    printf '  not a git repository — content check skipped\n'
fi

step 'build (warnings are errors)'
dotnet build --nologo || fail 'build'

step 'SDK package consumer'
./scripts/check-sdk-consumer.sh || fail 'SDK package is not self-contained'

step 'test'
log=$(mktemp)
trap 'rm -f "$log"' EXIT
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

step 'daemon tests'
cargo test --manifest-path daemon/Cargo.toml --quiet || fail 'daemon tests'

# MinVer embeds the commit-derived package version. Incremental builds can keep an old
# AssemblyInformationalVersion in a referenced project while another module is rebuilt at the
# current version, which makes otherwise identical platform assemblies differ. Clean both
# solutions before the release publish so every copied contract has one identity.
step 'clean release outputs'
dotnet clean launcher.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean launcher release outputs'
dotnet clean ../launcher-core/launcher-core.slnx --configuration Release --nologo >/dev/null || \
  fail 'clean core release outputs'
# `dotnet clean --runtime` needs a RID-specific restore that not every project declares. Remove
# only the RID release output trees; the next publish restores them at the current MinVer identity.
find . ../launcher-core -type d \
  \( -path '*/bin/Release/net10.0/linux-x64' -o -path '*/obj/Release/net10.0/linux-x64' \) \
  -prune -exec rm -rf {} +

step 'publish rl (self-contained single-file linux-x64)'
publish_dir=artifacts/rl-publish
game_root=artifacts/game-modules
archive=artifacts/rl-linux-x64.tar.gz
rm -rf "$publish_dir" "$game_root" "$archive"
mkdir -p "$publish_dir/modules"
dotnet publish src/Re.Cli.App/Re.Cli.App.csproj \
  --configuration Release \
  -p:PublishProfile=linux-x64 \
  --output "$publish_dir" \
  --nologo || fail 'publish rl'
[ -x "$publish_dir/rl" ] || fail 'published rl is missing or not executable'
[ "$(find "$publish_dir" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 2 ] || \
  fail 'publish output must contain rl and modules/'
find "$publish_dir" -type f -name '*.pdb' -print -quit | \
  grep -q . && fail 'publish output contains debug symbols'
find "$publish_dir" -type f -name '*.cs' -print -quit | \
  grep -q . && fail 'publish output contains source files'
strings -a "$publish_dir/rl" | grep -Eq 'Re\.Sample\.[[:alnum:]_.-]+\.pdb' && \
  fail 'sample plugin assembly was bundled into rl'

step 'publish modules (base + separate game packages)'
./scripts/publish-modules.sh "$publish_dir" "$game_root" || fail 'publish modules'
[ -f "$publish_dir/modules/accounts/module.json" ] || fail 'base is missing accounts'
[ -f "$publish_dir/modules/sharing/module.json" ] || fail 'base is missing sharing'
for manifest in "$publish_dir"/modules/*/module.json; do
  [ "$(jq -r '.kind // "extension"' "$manifest")" = game ] && \
    fail "base artifact contains game module $manifest"
done
find "$game_root" -mindepth 1 -maxdepth 1 -name '*.tar.gz' -print -quit | grep -q . || \
  fail 'no separately packaged game modules were produced'

step 'module provenance'
./scripts/check-module-provenance.sh "$publish_dir" || fail 'base module provenance'
# A module publish can leave MSBuild copy/hardlink work settling for a moment after
# the command returns. Archive the completed tree, and retry once if a stable tree was
# not yet observable; a second failure is real and remains fatal.
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$publish_dir" -czf "$archive" rl modules && archived=true || archived=false
if [ "$archived" != true ]; then
  sleep 1
  tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
    -C "$publish_dir" -czf "$archive" rl modules || fail 'archive rl and modules'
fi

step 'smoke published rl'
smoke_root=$(mktemp -d)
mkdir -p "$smoke_root/home" "$smoke_root/data" "$smoke_root/config" \
  "$smoke_root/cache" "$smoke_root/runtime" "$smoke_root/bundle" "$smoke_root/artifact"
trap 'rm -f "$log"; rm -rf "$smoke_root"' EXIT
tar -C "$smoke_root/artifact" -xzf "$archive" || fail 'extract rl artifact'
[ -x "$smoke_root/artifact/rl" ] || fail 'archived rl lost its executable mode'
[ "$(find "$smoke_root/artifact" -mindepth 1 -maxdepth 1 -printf . | wc -c)" -eq 2 ] || \
  fail 'the archive must contain rl and modules/'
[ -f "$smoke_root/artifact/modules/accounts/module.json" ] || \
  fail 'the archive is missing the accounts module manifest'
[ ! -e "$smoke_root/artifact/modules/accounts.microsoft" ] || \
  fail 'the base archive must not bundle the Microsoft provider'
[ ! -e "$smoke_root/artifact/modules/accounts.elyby" ] || \
  fail 'the base archive must not bundle the Ely.by provider'
[ -f "$smoke_root/artifact/modules/sharing/module.json" ] || \
  fail 'the archive is missing the sharing module manifest'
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
help=$(timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color --help) || \
  fail 'archived rl help required a runtime service, network, or system .NET'
[[ "$help" == *'USAGE'* && "$help" == *'COMMANDS'* ]] || \
  fail 'archived rl returned unexpected help output'
[[ "$help" == *'account'* && "$help" == *'share'* ]] || \
  fail 'archived rl did not load its platform modules'
for package_dir in "$game_root"/*/; do
  [ -f "$package_dir/module.json" ] || continue
  game_id=$(jq -r '.id // empty' "$package_dir/module.json")
  game_version=$(jq -r '.version // "0.0.0"' "$package_dir/module.json")
  [ -n "$game_id" ] || continue
  [[ "$help" != *"$game_id"* ]] || \
    fail "the base archive unexpectedly advertises game module $game_id"
  env "${smoke_env[@]}" "$smoke_root/artifact/rl" module install \
    "$PWD/$game_root/$game_id-$game_version.tar.gz" >/dev/null || \
    fail "archived rl could not install the separately shipped $game_id package"
done
help=$(timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color --help) || \
  fail 'archived rl help failed after installing game packages'
module_listing=$(env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color module list) || \
  fail 'module list failed after installing separate modules'
for package_dir in "$game_root"/*/; do
  [ -f "$package_dir/module.json" ] || continue
  game_id=$(jq -r '.id // empty' "$package_dir/module.json")
  package_kind=$(jq -r '.kind // "extension"' "$package_dir/module.json")
  if [ "$package_kind" = game ]; then
    [[ "$help" == *"$game_id"* ]] || \
      fail "installed game module $game_id is missing from help"
  else
    [[ "$module_listing" == *"$game_id"* ]] || \
      fail "installed extension module $game_id is missing from module list"
  fi
done
[[ "$module_listing" == *'user'* ]] || \
  fail 'module list did not report the user module root'
version=$(timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --version) || \
  fail 'archived rl did not start without an installed .NET runtime'
[[ "$version" == "rl "* ]] || fail "archived rl returned an unexpected version: $version"
env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color journal show >/dev/null || \
  fail 'archived rl could not cold-extract and open its native SQLite journal'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" account login offline --name SmokeUser \
  >/dev/null || fail 'archived rl could not create an offline account through its account module'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" account list | grep -q 'SmokeUser' || \
  fail 'archived rl did not persist the offline account'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" minecraft instance create Smoke \
  --game-version 1.20.1 >/dev/null || \
  fail 'archived rl could not create a durable named instance through its module'
env "${smoke_env[@]}" "$smoke_root/artifact/rl" minecraft instance list | grep -q 'smoke' || \
  fail 'archived rl did not persist the named instance across processes'
# Status renders through the loaded module's Spectre assembly, so a split copy of
# Spectre.Console.Ansi would fail here as a MissingMethodException rather than in production.
timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color minecraft status >/dev/null || \
  fail 'archived rl could not render the Minecraft status overview'
timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color rimworld status >/dev/null || \
  fail 'archived rl could not render the RimWorld status without a game install'
timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color valheim status >/dev/null || \
  fail 'archived rl could not render the Valheim status without Steam'
timeout 15 env "${smoke_env[@]}" "$smoke_root/artifact/rl" --no-color minecraft instance show smoke >/dev/null || \
  fail 'archived rl could not cold-extract its native raster support'
icon=$(find "$smoke_root/cache" -type f -name '*.png' -print -quit)
[ -n "$icon" ] && [ "$(od -An -tx1 -N8 "$icon" | tr -d ' \n')" = '89504e470d0a1a0a' ] || \
  fail 'archived rl did not generate a PNG instance icon'

step 'daemon attach ownership'
./scripts/check-daemon-attach.sh "$smoke_root/artifact/rl" || fail 'daemon attach ownership'

step 'fresh module template'
./scripts/check-module-template.sh || fail 'module template is not loadable'

step 'linux package lifecycle'
linux_game_package=$(find "$game_root" -name 'minecraft-*.tar.gz' -print -quit)
[ -n "$linux_game_package" ] || fail 'Minecraft game package is missing'
./scripts/check-linux-package.sh "$archive" "$linux_game_package" || \
  fail 'linux package lifecycle'

step 'desktop package'
if command -v flutter >/dev/null 2>&1; then
  ./scripts/check-desktop-package.sh --build || fail 'desktop package check'
else
  printf 'desktop package skipped: flutter is not installed on this host\n'
fi

printf '\n\033[32mGATE GREEN\033[0m — launcher: %s passed, %s skipped; rl published and smoked\n' \
  "$passed" "$skipped"
