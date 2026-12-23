#!/usr/bin/env bash
# The architectural rules that a build cannot infer: the base artifact is game-free, rook-core
# never points at the app, and the presentation/tooling layers keep their dependency direction.
# A rule that is only prose is a rule until the first convenient exception; this script is the
# mechanical version and runs in the launcher gate.
set -euo pipefail
cd "$(dirname "$0")/.."
export LC_ALL=C

fail() { printf '\n\033[31mARCHITECTURE FAILED\033[0m — %s\n' "$1" >&2; exit 1; }
step() { printf '\n» %s\n' "$1"; }

# Matching source lines under the given paths, ignoring build output. The optional allowlist is
# an extended regex of repository-relative path prefixes whose matches are ignored.
source_matches() {
    local pattern=$1 allow=${2:-}
    shift 2
    local matches
    matches=$(grep -rnE "$pattern" "$@" --include='*.cs' 2>/dev/null \
        | grep -vE '/(bin|obj)/' || true)
    if [ -n "$allow" ] && [ -n "$matches" ]; then
        matches=$(printf '%s\n' "$matches" | grep -vE "^(${allow}):" || true)
    fi
    printf '%s' "$matches"
}

# ProjectReference Include values with backslashes normalized to forward slashes.
project_references() {
    grep -E 'ProjectReference' "$1" 2>/dev/null \
        | sed -n 's/.*Include="\([^"]*\)".*/\1/p' \
        | tr '\\' '/' || true
}

# Desktop core dependency rules: only the typed API contract and daemon client are allowed; no
# package dependencies, UI toolkit, CLI, host, application implementation, module loader or fake.
desktop_core_bad_refs() {
    local project=$1 refs bad
    refs=$(project_references "$project")
    bad=$(printf '%s\n' "$refs" \
        | grep -vE '^\.\./\.\./\.\./src/(Re\.Product/Re\.Product|Re\.Daemon\.Client/Re\.Daemon\.Client)\.csproj$' || true)
    if [ -n "$bad" ]; then
        printf '%s\n' "$bad"
    fi
    grep -nE '<PackageReference' "$project" 2>/dev/null || true
}

# Forbidden source patterns inside Rook.Desktop.Core: toolkit, CLI/host/application assemblies,
# process launch, argument vectors, fake gateways and retired desktop toolchains.
desktop_core_forbidden_sources='\b(Avalonia|Spectre|Re\.Cli|Re\.LauncherHost|Re\.Modules|Re\.Module\.Sdk|Re\.Platform\.Local|Respect\.CommandLine|FakeLauncherGateway|LauncherGateway|Process\.Start|ProcessStartInfo|RunCommand|StartCommand|Argv|argv|Rook\.Desktop\.App|HyPrism|Flutter|Dart)\b|prism_ui|Re\.PayloadGen'

desktop_core_bad_sources() {
    local root=$1
    source_matches "$desktop_core_forbidden_sources" '' "$root"
}

# Retired Flutter/Dart desktop payload stack signatures. Historical release notes and the local
# .claude state are excluded; a bare apps/desktop tree is deliberately allowed for the future C#
# client, so only toolchain/codegen names are matched.
legacy_desktop_pattern='pubspec\.yaml|\.dart_tool|\bflutter\b|prism_ui|Re\.PayloadGen|payload-schemas\.json|check-gui-payloads|scripts/(package-desktop|install-desktop|check-desktop-package|desktop)\.(sh|ps1)|\.github/workflows/desktop-packaging\.yml'

legacy_desktop_matches() {
    local root=$1
    grep -rnEi "$legacy_desktop_pattern" "$root" \
        --exclude-dir=.git --exclude-dir=.claude --exclude-dir=artifacts \
        --exclude-dir=bin --exclude-dir=obj --exclude-dir=build --exclude-dir=node_modules \
        2>/dev/null \
        | grep -vE "^(\./)?(\.github/release-notes/|scripts/check-architecture\.sh:)" || true
}

legacy_desktop_paths() {
    local root=$1 path
    for path in \
        tools/Re.PayloadGen \
        protocol/payload-schemas.json \
        scripts/check-gui-payloads.sh \
        scripts/package-desktop.sh \
        scripts/install-desktop.sh \
        scripts/check-desktop-package.sh \
        scripts/desktop.sh \
        scripts/desktop.ps1 \
        .github/workflows/desktop-packaging.yml; do
        if [ -e "$root/$path" ]; then
            printf '%s\n' "$path"
        fi
    done
    (
        cd "$root" || exit 1
        find . \
            \( -name .git -o -name .claude -o -name artifacts -o -name bin -o -name obj \
               -o -name build -o -name node_modules \) -prune -o \
            \( -name pubspec.yaml -o -name pubspec.lock -o -name .dart_tool \
               -o -name payloads.g.dart \) -print
    ) | sed 's|^\./||'
}

retired_daemon_pattern='\b(LegacyDaemonWireHost|DaemonGateway|DaemonComposition|ProcessDaemonLauncher|CommandSessionHost|OperationSessionHost|OperationEventHub|DaemonProtocol|DaemonServer|DaemonOperationRecord|DaemonCommandHistoryRecord|DaemonBackground|DaemonStartupLock|IDaemonLauncher|DaemonRecovery|CommandEnvelope)\b|\b(Argv|RunCommand|StartCommand)\b|\bDaemonFrame\b([^<]|$)|daemon\.probe'
frozen_daemon_contract='src/Re\.Module\.Contracts/Application/DaemonContracts\.cs|src/Re\.Module\.Contracts/Application/SubmitContracts\.cs|src/Re\.Module\.Contracts/ModuleContracts\.cs|src/Re\.Module\.Contracts/ModuleConformance\.cs|src/Re\.Module\.Testing/ModuleTestHost\.cs|src/Re\.Modules/LauncherModuleLoader\.cs|src/Re\.Sandbox\.Guest/GuestModuleConfiguration\.cs'

# Synthetic violation check: a guard whose patterns silently stop matching would pass an unchanged
# repository. Exercise the same scanner on throwaway files before scanning the tree: a retired
# symbol must be caught, live protocol/client names must not collide by substring, and the frozen
# contract-4 allowlist must keep its named files and reject a stray reference.
probe_dir=$(mktemp -d)
trap 'rm -rf "$probe_dir"' EXIT
mkdir -p "$probe_dir/src/Re.Daemon.Client" "$probe_dir/src/Re.Module.Contracts/Application"
cat >"$probe_dir/src/Re.Daemon.Client/Violation.cs" <<'EOF'
internal static class Hidden { private const string Old = "DaemonGateway"; }
EOF
cat >"$probe_dir/src/Re.Daemon.Client/Live.cs" <<'EOF'
internal sealed record DaemonFrame<T>(int Value);
internal static class LiveProbe
{
    private const string Names = "DaemonClient DaemonClientOptions DaemonProtocolJsonContext DaemonServerErrors DaemonProcessLauncher";
}
EOF
[ -n "$(source_matches "$retired_daemon_pattern" '' "$probe_dir/src/Re.Daemon.Client/Violation.cs")" ] || \
    fail 'guard self-check did not detect a synthetic retired daemon symbol'
live_matches=$(source_matches "$retired_daemon_pattern" '' "$probe_dir/src/Re.Daemon.Client/Live.cs")
[ -z "$live_matches" ] || fail "guard self-check flagged live daemon protocol/client names:
$live_matches"

cat >"$probe_dir/src/Re.Module.Contracts/Application/DaemonContracts.cs" <<'EOF'
internal sealed class FrozenContract { private DaemonRequest? _request; }
EOF
cat >"$probe_dir/src/Re.Module.Contracts/Stray.cs" <<'EOF'
internal sealed class StrayContract { private DaemonRequest? _request; }
EOF
stray_request=$(cd "$probe_dir" && source_matches '\bDaemonRequest\b' "$frozen_daemon_contract" src)
printf '%s' "$stray_request" | grep -q 'Stray.cs' || \
    fail 'guard self-check did not detect a stray DaemonRequest'
if printf '%s' "$stray_request" | grep -q 'DaemonContracts.cs'; then
    fail 'guard self-check failed to allow the frozen contract-4 DaemonRequest file'
fi

mkdir -p "$probe_dir/apps/desktop/Rook.Desktop.App" "$probe_dir/tools/Re.PayloadGen"
cat >"$probe_dir/apps/desktop/Rook.Desktop.App/App.cs" <<'EOF'
internal static class App { private const string Name = "Rook desktop"; }
EOF
cat >"$probe_dir/apps/desktop/pubspec.yaml" <<'EOF'
name: rook_desktop
EOF
cat >"$probe_dir/legacy.txt" <<'EOF'
flutter build linux --release
EOF
legacy_probe=$(legacy_desktop_matches "$probe_dir")
printf '%s' "$legacy_probe" | grep -q 'legacy.txt' || \
    fail 'guard self-check did not detect a synthetic Flutter marker'
[ -n "$(legacy_desktop_paths "$probe_dir")" ] || \
    fail 'guard self-check did not detect a synthetic retired desktop path'
rm -f "$probe_dir/legacy.txt" "$probe_dir/apps/desktop/pubspec.yaml"
[ -z "$(legacy_desktop_matches "$probe_dir")" ] || \
    fail 'guard self-check flagged a generic apps/desktop tree or content'
rm -rf "$probe_dir/tools/Re.PayloadGen"
[ -z "$(legacy_desktop_paths "$probe_dir")" ] || \
    fail 'guard self-check flagged a clean tree'

# Desktop core self-check: the same reference/source predicates must reject a forbidden project
# dependency, package dependency, toolkit name, process launch or argument vector, and accept a
# clean project that follows the dependency contract.
mkdir -p "$probe_dir/apps/desktop/Rook.Desktop.Core"
cat >"$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\..\src\Re.Application\Re.Application.csproj" />
  </ItemGroup>
</Project>
EOF
[ -n "$(desktop_core_bad_refs "$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj")" ] || \
    fail 'guard self-check did not detect a synthetic desktop core project dependency violation'

cat >"$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\..\src\Re.Product\Re.Product.csproj" />
    <ProjectReference Include="..\..\..\src\Re.Daemon.Client\Re.Daemon.Client.csproj" />
    <PackageReference Include="Avalonia" />
  </ItemGroup>
</Project>
EOF
[ -n "$(desktop_core_bad_refs "$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj")" ] || \
    fail 'guard self-check did not detect a synthetic desktop core package dependency violation'

cat >"$probe_dir/apps/desktop/Rook.Desktop.Core/Violation.cs" <<'EOF'
internal static class Violation
{
    private const string Toolkit = "Avalonia";
    private const string Gateway = "FakeLauncherGateway";
    private static void Start() { System.Diagnostics.Process.Start("rl"); }
}
EOF
[ -n "$(desktop_core_bad_sources "$probe_dir/apps/desktop/Rook.Desktop.Core")" ] || \
    fail 'guard self-check did not detect a synthetic desktop core source violation'

cat >"$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\..\..\src\Re.Product\Re.Product.csproj" />
    <ProjectReference Include="..\..\..\src\Re.Daemon.Client\Re.Daemon.Client.csproj" />
  </ItemGroup>
</Project>
EOF
cat >"$probe_dir/apps/desktop/Rook.Desktop.Core/Violation.cs" <<'EOF'
internal static class CleanCore { private const string Name = "toolkit-neutral desktop core"; }
EOF
[ -z "$(desktop_core_bad_refs "$probe_dir/apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj")" ] || \
    fail 'guard self-check flagged a clean desktop core project'
[ -z "$(desktop_core_bad_sources "$probe_dir/apps/desktop/Rook.Desktop.Core")" ] || \
    fail 'guard self-check flagged a clean desktop core source tree'
rm -rf "$probe_dir/apps/desktop/Rook.Desktop.Core"

step 'rook-core does not reference the app'
core_offenders=$(grep -rnE 'RookRoot|(\.\./)+rook/|(\.\.\\)+rook\\' \
    ../rook-core --include='*.csproj' --include='*.props' --include='*.targets' 2>/dev/null || true)
[ -z "$core_offenders" ] || fail "rook-core points at the launcher:
$core_offenders"

step 'base source names no official game'
# `modules/` here means the bundled modules; game modules live in rook-games and are discovered at
# runtime. The game-name set is owned by workspace.json so this check and the workspace conductor
# cannot drift.
manifest='workspace/workspace.json'
[ -f "$manifest" ] || fail "missing $manifest; the game-free base list is owned by rook/workspace/workspace.json"
command -v jq >/dev/null 2>&1 || fail "jq is required to read $manifest"
game_names=$(jq -r '.gameNames | join("|")' "$manifest")
[ -n "$game_names" ] || fail "$manifest gameNames is empty"
game_offenders=$(grep -rniE "\b($game_names)\b" \
    src modules --include='*.cs' --include='*.json' --include='*.csproj' 2>/dev/null \
    | grep -vE '/(bin|obj)/' || true)
[ -z "$game_offenders" ] || fail "base source names a game:
$game_offenders"

step 'dependency direction'
grep -q 'ProjectReference Include=.*Re\.Application' src/Re.Product/Re.Product.csproj && \
    fail 'Re.Product must not reference Re.Application'
grep -q 'ProjectReference Include=.*Re\.Module\.Sdk' src/Re.Modules/Re.Modules.csproj && \
    fail 'Re.Modules must not reference the SDK bundle'
grep -q 'ProjectReference Include=.*Re\.Product' src/Re.Sharing/Re.Sharing.csproj && \
    fail 'Re.Sharing must reference Re.Module.Contracts, not Re.Product'
grep -q 'ProjectReference Include=.*Re\.Application' src/Re.Platform.Local/Re.Platform.Local.csproj && \
    fail 'Re.Platform.Local must not reference Re.Application'
grep -q 'ProjectReference Include=.*Re\.Cli\.App' src/Re.LauncherHost/Re.LauncherHost.csproj && \
    fail 'Re.LauncherHost must not reference the CLI executable'
grep -q 'ProjectReference Include=.*Re\.LauncherHost' src/Re.Product/Re.Product.csproj && \
    fail 'Re.Product must not reference Re.LauncherHost'
grep -q 'ProjectReference Include=.*Re\.LauncherHost' src/Re.Application/Re.Application.csproj && \
    fail 'Re.Application must not reference Re.LauncherHost'

step 'daemon dependency direction'
protocol_project=src/Re.Daemon.Protocol/Re.Daemon.Protocol.csproj
client_project=src/Re.Daemon.Client/Re.Daemon.Client.csproj
server_project=src/Re.Daemon/Re.Daemon.csproj
for project in "$protocol_project" "$client_project" "$server_project"; do
    [ -f "$project" ] || fail "missing daemon project $project"
done

protocol_refs=$(project_references "$protocol_project")
printf '%s\n' "$protocol_refs" | grep -qxF '../Re.Product/Re.Product.csproj' || \
    fail 'Re.Daemon.Protocol must reference Re.Product'
bad=$(printf '%s\n' "$protocol_refs" \
    | grep -vE '^\.\./Re\.Product/Re\.Product\.csproj$' || true)
[ -z "$bad" ] || fail "Re.Daemon.Protocol may reference only Re.Product:
$bad"
if grep -q 'PackageReference' "$protocol_project"; then
    fail 'Re.Daemon.Protocol must not take package dependencies'
fi

client_refs=$(project_references "$client_project")
bad=$(printf '%s\n' "$client_refs" \
    | grep -vE '^\.\./Re\.Daemon\.Protocol/Re\.Daemon\.Protocol\.csproj$|^\.\./Re\.Product/Re\.Product\.csproj$' || true)
[ -z "$bad" ] || fail "Re.Daemon.Client may reference only Re.Daemon.Protocol and Re.Product:
$bad"
printf '%s\n' "$client_refs" | grep -qxF '../Re.Daemon.Protocol/Re.Daemon.Protocol.csproj' || \
    fail 'Re.Daemon.Client must reference Re.Daemon.Protocol'
printf '%s\n' "$client_refs" | grep -qxF '../Re.Product/Re.Product.csproj' || \
    fail 'Re.Daemon.Client must reference Re.Product'
if grep -q 'PackageReference' "$client_project"; then
    fail 'Re.Daemon.Client must not take package dependencies'
fi

bad=$(grep -nE '<(ProjectReference|PackageReference)[^>]*(Re\.Cli|Spectre|Avalonia)' \
    "$server_project" || true)
[ -z "$bad" ] || fail "Re.Daemon must not reference the CLI, Spectre or Avalonia:
$bad"
bad=$(source_matches '\bRe\.Cli\b|\bSpectre\b|\bAvalonia\b' '' src/Re.Daemon)
[ -z "$bad" ] || fail "Re.Daemon sources must not mention the CLI, Spectre or Avalonia:
$bad"
bad=$(source_matches '\bRe\.Host\b|\bRe\.Cli\b|\bRe\.LauncherHost\b|\bSpectre\b|\bAvalonia\b' '' \
    src/Re.Daemon.Client)
[ -z "$bad" ] || fail "Re.Daemon.Client sources must not mention Host, CLI, LauncherHost, Spectre or Avalonia:
$bad"

for project in src/Re.LauncherHost/Re.LauncherHost.csproj \
               src/Re.Application/Re.Application.csproj; do
    bad=$(grep -nE '<(ProjectReference|PackageReference)[^>]*Re\.Daemon' "$project" || true)
    [ -z "$bad" ] || fail "$project must not reference Re.Daemon*:
$bad"
done
bad=$(grep -nE '<(ProjectReference|PackageReference)[^>]*(Re\.Daemon|Spectre)' \
    src/Re.Modules/Re.Modules.csproj || true)
[ -z "$bad" ] || fail "Re.Modules must not reference Re.Daemon or Spectre:
$bad"
bad=$(grep -nE '<(ProjectReference|PackageReference)[^>]*Re\.Daemon' \
    src/Re.Cli/Re.Cli.csproj || true)
[ -z "$bad" ] || fail "Re.Cli must not reference Re.Daemon*:
$bad"

step 'daemon AOT surface stays protocol and client only'
probe_project=tools/Re.Daemon.AotProbe/Re.Daemon.AotProbe.csproj
[ -f "$probe_project" ] || fail "missing daemon AOT probe $probe_project"
probe_refs=$(project_references "$probe_project")
bad=$(printf '%s\n' "$probe_refs" \
    | grep -vE '^\.\./\.\./src/Re\.Daemon\.Protocol/Re\.Daemon\.Protocol\.csproj$|^\.\./\.\./src/Re\.Daemon\.Client/Re\.Daemon\.Client\.csproj$' || true)
[ -z "$bad" ] || fail "Re.Daemon.AotProbe may reference only Re.Daemon.Protocol and Re.Daemon.Client:
$bad"
printf '%s\n' "$probe_refs" \
    | grep -qxF '../../src/Re.Daemon.Protocol/Re.Daemon.Protocol.csproj' || \
    fail 'Re.Daemon.AotProbe must reference Re.Daemon.Protocol'
printf '%s\n' "$probe_refs" \
    | grep -qxF '../../src/Re.Daemon.Client/Re.Daemon.Client.csproj' || \
    fail 'Re.Daemon.AotProbe must reference Re.Daemon.Client'
if grep -q 'PackageReference' "$probe_project"; then
    fail 'Re.Daemon.AotProbe must not take package dependencies'
fi
grep -qF '<IsAotCompatible>true</IsAotCompatible>' "$protocol_project" || \
    fail 'Re.Daemon.Protocol must stay IsAotCompatible'
grep -qF '<IsAotCompatible>true</IsAotCompatible>' "$client_project" || \
    fail 'Re.Daemon.Client must stay IsAotCompatible'
if grep -qE 'PublishAot|IsAotCompatible' "$server_project"; then
    fail 'Re.Daemon server must not be marked AOT-compatible or PublishAot'
fi
grep -q 'Re.Daemon.AotProbe.csproj' gate.sh || \
    fail 'gate.sh must publish the daemon protocol/client AOT probe'

step 'desktop core dependency direction and AOT surface'
desktop_core_project=apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj
[ -f "$desktop_core_project" ] || fail "missing desktop core project $desktop_core_project"
bad=$(desktop_core_bad_refs "$desktop_core_project")
[ -z "$bad" ] || fail "Rook.Desktop.Core may reference only Re.Product and Re.Daemon.Client without package dependencies:
$bad"
grep -qF '<IsAotCompatible>true</IsAotCompatible>' "$desktop_core_project" || \
    fail 'Rook.Desktop.Core must stay IsAotCompatible'
bad=$(desktop_core_bad_sources apps/desktop/Rook.Desktop.Core)
[ -z "$bad" ] || fail "Rook.Desktop.Core must not reference UI/CLI/host toolkits, process launch, argv or fake launchers:
$bad"

desktop_core_probe=tools/Rook.Desktop.Core.AotProbe/Rook.Desktop.Core.AotProbe.csproj
[ -f "$desktop_core_probe" ] || fail "missing desktop core AOT probe $desktop_core_probe"
core_probe_refs=$(project_references "$desktop_core_probe")
bad=$(printf '%s\n' "$core_probe_refs" \
    | grep -vE '^\.\./\.\./apps/desktop/Rook\.Desktop\.Core/Rook\.Desktop\.Core\.csproj$' || true)
[ -z "$bad" ] || fail "Rook.Desktop.Core.AotProbe may reference only Rook.Desktop.Core:
$bad"
printf '%s\n' "$core_probe_refs" \
    | grep -qxF '../../apps/desktop/Rook.Desktop.Core/Rook.Desktop.Core.csproj' || \
    fail 'Rook.Desktop.Core.AotProbe must reference Rook.Desktop.Core'
if grep -q 'PackageReference' "$desktop_core_probe"; then
    fail 'Rook.Desktop.Core.AotProbe must not take package dependencies'
fi
grep -qF '<PublishAot>true</PublishAot>' "$desktop_core_probe" || \
    fail 'Rook.Desktop.Core.AotProbe must keep PublishAot enabled'
grep -q 'Rook.Desktop.Core.AotProbe.csproj' gate.sh || \
    fail 'gate.sh must publish the desktop core AOT probe'

step 'Respect UI and its gallery are independent of the launcher'
respect_ui=apps/desktop/Respect.Avalonia.UI
respect_gallery=apps/desktop/Respect.Avalonia.UI.Gallery
[ -f "$respect_ui/Respect.Avalonia.UI.csproj" ] && [ -f "$respect_gallery/Respect.Avalonia.UI.Gallery.csproj" ] || \
    fail 'missing standalone Respect UI or gallery'
[ -z "$(project_references "$respect_ui/Respect.Avalonia.UI.csproj")" ] || \
    fail 'Respect.Avalonia.UI must not depend on launcher projects'
[ "$(project_references "$respect_gallery/Respect.Avalonia.UI.Gallery.csproj")" = '../Respect.Avalonia.UI/Respect.Avalonia.UI.csproj' ] || \
    fail 'the controls gallery must consume only the standalone UI project'

step 'desktop presentations compile independently of the application'
for name in Rook.Desktop.Sdk Rook.Desktop.Play Rook.Desktop.Library Rook.Desktop.Discover; do
    project="apps/desktop/$name/$name.csproj"
    [ -f "$project" ] || fail "missing desktop project $project"
    bad=$(project_references "$project" \
        | grep -E 'Rook\.Desktop\.App|Re\.(Cli|LauncherHost|Application|Modules|Platform\.Local)' || true)
    [ -z "$bad" ] || fail "$name must not depend on the shell or product implementation:
$bad"
done

# Rook.Desktop.App uses Avalonia but stays a thin shell over Core: it may not
# reach into the CLI, host, application implementation or retired toolchains.
desktop_app_project=apps/desktop/Rook.Desktop.App/Rook.Desktop.App.csproj
if [ -f "$desktop_app_project" ]; then
    app_refs=$(project_references "$desktop_app_project")
    printf '%s\n' "$app_refs" | grep -qxF '../Rook.Desktop.Core/Rook.Desktop.Core.csproj' || \
        fail 'Rook.Desktop.App must reference Rook.Desktop.Core'
    bad=$(printf '%s\n' "$app_refs" \
        | grep -E 'Re\.(Cli|LauncherHost|Application|Modules|Module\.Sdk|Platform\.Local)|Spectre|Respect\.CommandLine' || true)
    [ -z "$bad" ] || fail "Rook.Desktop.App must not reference CLI, host, application, module loader or retired toolkits:
$bad"
    bad=$(source_matches '\b(FakeLauncherGateway|LauncherGateway|RunCommand|StartCommand|Argv|argv|prism_ui|Re\.PayloadGen|HyPrism|Flutter|Dart)\b' '' apps/desktop/Rook.Desktop.App)
    [ -z "$bad" ] || fail "Rook.Desktop.App must not contain argv/fake gateway or retired toolchain code:
$bad"
fi

step 'retired daemon and argv stack symbols stay gone'
bad=$(source_matches "$retired_daemon_pattern" '' \
    src/Re.Daemon src/Re.Daemon.Client src/Re.Daemon.Protocol \
    src/Re.Cli.App src/Re.Cli src/Re.LauncherHost src/Re.Application src/Re.Modules)
[ -z "$bad" ] || fail "retired daemon/argv symbols returned:
$bad"

bad=$(source_matches '\bDaemonClient\b' '' \
    src/Re.Application src/Re.LauncherHost src/Re.Daemon src/Re.Daemon.Protocol src/Re.Modules)
[ -z "$bad" ] || fail "old Re.Application.Operations.DaemonClient returned:
$bad"
bad=$(source_matches 'Re\.Application\.Operations\.DaemonClient' '' \
    src/Re.Daemon src/Re.Daemon.Client src/Re.Daemon.Protocol \
    src/Re.Cli.App src/Re.Cli src/Re.LauncherHost src/Re.Application src/Re.Modules)
[ -z "$bad" ] || fail "old fully-qualified DaemonClient returned:
$bad"

bad=$(source_matches '\b(DaemonRequest|AddDaemonHandler)\b' "$frozen_daemon_contract" src)
[ -z "$bad" ] || fail "DaemonRequest/AddDaemonHandler escaped the frozen contract-4 allowlist:
$bad"

step 'process launch sites stay allowlisted'
process_allow='src/Re\.Daemon\.Client/DaemonProcessLauncher\.cs|src/Re\.LauncherHost/ActiveComposition\.cs|src/Re\.Cli\.App/CaptureProductPlugin\.cs|src/Re\.Cli\.App/ProductUpdateService\.cs|src/Re\.GameKit/ToolRunner\.cs|src/Re\.Kernel/ProcessSupervisor\.cs|src/Re\.Platform\.Local/ExternalHandoff\.cs|src/Re\.Platform\.Local/JavaRuntimeProbe\.cs|src/Re\.Platform\.Local/ProcessSessions\.cs|src/Re\.Platform\.Local/Sandbox/SandboxExecutor\.cs|src/Re\.Platform\.Local/Secrets/SecretToolBackend\.cs'
bad=$(source_matches 'Process\.Start|ProcessStartInfo' "$process_allow" src)
[ -z "$bad" ] || fail "Process.Start/ProcessStartInfo must stay in the allowlisted launch sites:
$bad"

step 'removed Rust daemon edge and packaging references stay absent'
[ ! -e daemon ] || fail 'daemon/ Rust crate must stay removed'
[ ! -e protocol/rook ] || fail 'protocol/rook/ (launcher.proto edge) must stay removed'
legacy_edge='\brookd\b|daemon[/\\]Cargo|launcher\.proto|check-daemon-attach|check-desktop-daemon|check-library-desktop|daemon\.probe|grpc_launcher'
bad=$(grep -rnEi "$legacy_edge" scripts gate.sh .github installer \
    --include='*.sh' --include='*.ps1' --include='*.yml' --include='*.yaml' --include='*.iss' \
    2>/dev/null \
    | grep -vE '^scripts/check-architecture\.sh:' || true)
[ -z "$bad" ] || fail "old Rust/gRPC daemon edge references returned:
$bad"

step 'retired Flutter/Dart desktop payload stack stays removed'
desktop_paths=$(legacy_desktop_paths .)
[ -z "$desktop_paths" ] || fail "retired Flutter desktop paths returned:
$desktop_paths"
bad=$(legacy_desktop_matches .)
[ -z "$bad" ] || fail "legacy Flutter/Dart payload or desktop stack references returned:
$bad"

printf '\n\033[32mARCHITECTURE GREEN\033[0m — game-free base, no upward references\n'
