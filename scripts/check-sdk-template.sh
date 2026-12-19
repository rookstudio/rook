#!/usr/bin/env bash
# Proves the public SDK path, not the project-reference path: a scaffold created with a package
# version restores Re.Module.Contracts from the feed beside the launcher, compiles outside the
# launcher tree, and runs its generated conformance test.
set -euo pipefail

cd "$(dirname "$0")/.."
rl=${RL_BINARY:-artifacts/rl-publish/rl}
[ -x "$rl" ] || {
    printf 'missing published rl at %s; run the full gate first\n' "$rl" >&2
    exit 1
}
version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' src/Re.Module.Contracts/Re.Module.Contracts.csproj | head -1)
[ -n "$version" ] || { printf 'contracts package has no Version\n' >&2; exit 1; }
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
[ -s "$feed/Re.Module.Contracts.$version.nupkg" ] || {
    printf 'SDK feed is missing Re.Module.Contracts %s; run scripts/pack-sdk.sh first\n' "$version" >&2
    exit 1
}
[ -s "$feed/Re.Module.Analyzers.$version.nupkg" ] || {
    printf 'SDK feed is missing Re.Module.Analyzers %s; run scripts/pack-sdk.sh first\n' "$version" >&2
    exit 1
}

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
mkdir -p "$root/home" "$root/dotnet" "$root/state" "$root/data" "$root/config" \
    "$root/output" "$root/packages"
module=TemplatePackageProbe

env -u RL_MODULES \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color module new "$module" \
        --output "$root/output" \
        --contracts-version "$version" \
        --testing-version "$version" \
        --sdk-feed "$feed" >/dev/null

root_project="$root/output/$module/$module.csproj"
tests="$root/output/$module/tests/$module.Tests/$module.Tests.csproj"
[ -f "$root_project" ] && [ -f "$tests" ] || {
    printf 'package scaffold did not create the expected projects\n' >&2
    exit 1
}
grep -q "<PackageReference Include=\"Re.Module.Contracts\" Version=\"$version\"" "$root_project" || {
    printf 'scaffold did not use the public contracts package\n' >&2
    cat "$root_project" >&2
    exit 1
}
grep -q "<PackageReference Include=\"Re.Module.Testing\" Version=\"$version\"" "$tests" || {
    printf 'scaffold did not use the packaged test host\n' >&2
    cat "$tests" >&2
    exit 1
}
grep -q "<PackageReference Include=\"Re.Module.Analyzers\" Version=\"$version\"" "$root_project" || {
    printf 'scaffold did not add the build-only analyzer package\n' >&2
    cat "$root_project" >&2
    exit 1
}
grep -q 'PrivateAssets="all"' "$root_project" || {
    printf 'scaffold did not keep the analyzer package private\n' >&2
    cat "$root_project" >&2
    exit 1
}
grep -q 'ProjectReference' "$root_project" && {
    printf 'package scaffold unexpectedly contains a ProjectReference\n' >&2
    exit 1
}

config="$root/output/$module/nuget.config"
[ -f "$config" ] || {
    printf 'package scaffold did not write a nuget.config for the SDK feed\n' >&2
    exit 1
}
grep -q "value=\"$feed\"" "$config" || {
    printf 'package scaffold did not point at the launcher SDK feed\n' >&2
    cat "$config" >&2
    exit 1
}

env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet restore "$tests" \
    --nologo >"$root/restore.log" 2>&1 || {
    cat "$root/restore.log" >&2
    exit 1
}
env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet test "$tests" \
    --configuration Release \
    --no-restore \
    --nologo \
    -v:minimal >"$root/test.log" 2>&1 || {
    cat "$root/test.log" >&2
    exit 1
}
grep -q 'Passed:' "$root/test.log" || {
    printf 'package scaffold tests produced no pass summary\n' >&2
    cat "$root/test.log" >&2
    exit 1
}

# The analyzer must load from the scaffold's package restore. Inject a registration whose command
# has no [Command]; compiling the real generated project must fail with ROOK1001. Remove the probe
# before publishing so the remaining flow still proves the clean scaffold.
probe="$root/output/$module/AnalyzerProbe.cs"
cat >"$probe" <<'EOF'
using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace AnalyzerProbe;

internal sealed class ProbePlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) =>
        builder.AddCommand<ProbeCommand, ProbeInput, ProductCommandResult>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class ProbeCommand : ICommand<ProbeInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        ProbeInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(ProductCommandResult.Success("Probe", "probe"));
}

internal sealed record ProbeInput(
    [property: Argument("value", help: "Probe value.")] string Value);
EOF
if env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet build "$root_project" --configuration Release --nologo \
    >"$root/analyzer.log" 2>&1; then
    printf 'scaffold built a command without [Command]; the analyzer did not run\n' >&2
    cat "$root/analyzer.log" >&2
    exit 1
fi
grep -q 'ROOK1001' "$root/analyzer.log" || {
    printf 'the failing scaffold build did not report ROOK1001\n' >&2
    cat "$root/analyzer.log" >&2
    exit 1
}
rm -f "$probe"

publish="$root/output/$module/publish"
rid=${RID:-linux-x64}
env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet publish "$root_project" \
    --configuration Release \
    --runtime "$rid" \
    --self-contained false \
    --output "$publish" \
    --nologo >"$root/publish.log" 2>&1 || {
    cat "$root/publish.log" >&2
    exit 1
}
[ -f "$publish/module.json" ] && [ -f "$publish/$module.dll" ] || {
    printf 'package scaffold publish is missing its manifest or assembly\n' >&2
    exit 1
}
jq -e '.schemaVersion == 5
    and (.contributes.games | length) == 1
    and .contributes.games[0].id == ("eco:" + .id)' "$publish/module.json" >/dev/null || {
    printf 'package scaffold did not publish a schema-5 game catalog\n' >&2
    cat "$publish/module.json" >&2
    exit 1
}
env -u RL_MODULES \
    HOME="$root/home" \
    DOTNET_CLI_HOME="$root/dotnet" \
    XDG_STATE_HOME="$root/state" \
    XDG_DATA_HOME="$root/data" \
    XDG_CONFIG_HOME="$root/config" \
    "$rl" --no-color module verify "$publish" --load >"$root/verify.log" 2>&1 || {
    cat "$root/verify.log" >&2
    exit 1
}
grep -q 'entry metadata' "$root/verify.log" || {
    printf 'package scaffold verify did not report data-only validation evidence\n' >&2
    exit 1
}

printf 'SDK package scaffold passed: %s\n' "$root/output/$module"
