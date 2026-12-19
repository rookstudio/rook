#!/usr/bin/env bash
# Proves the analyzer package path, not a project reference: a consumer outside this checkout
# restores Re.Module.Contracts and Re.Module.Analyzers from the local SDK feed, builds a clean
# module, and then fails with ROOK1001 when a command is registered without [Command].
set -euo pipefail

cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -1)
[ -n "$version" ] || { printf 'analyzer package check: SDK has no explicit Version\n' >&2; exit 1; }
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
for package in Re.Module.Contracts Re.Module.Analyzers; do
    [ -s "$feed/$package.$version.nupkg" ] || {
        printf 'analyzer package check: %s is missing; run scripts/pack-sdk.sh first\n' \
            "$feed/$package.$version.nupkg" >&2
        exit 1
    }
done

analyzer_package="$feed/Re.Module.Analyzers.$version.nupkg"
entries=$(unzip -Z1 "$analyzer_package")
for entry in analyzers/dotnet/cs/Re.Module.Analyzers.dll build/Re.Module.Analyzers.targets; do
    grep -qx "$entry" <<<"$entries" || {
        printf 'analyzer package check: %s is missing %s\n' "$analyzer_package" "$entry" >&2
        exit 1
    }
done
grep -q '^lib/' <<<"$entries" && {
    printf 'analyzer package check: %s must not expose compile/runtime lib assets\n' \
        "$analyzer_package" >&2
    exit 1
}

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
mkdir -p "$root/home" "$root/dotnet" "$root/packages"
cat >"$root/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="sdk-feed" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
EOF
cat >"$root/Consumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Re.Module.Contracts" Version="$version" />
    <PackageReference Include="Re.Module.Analyzers" Version="$version"
                      PrivateAssets="all"
                      IncludeAssets="runtime; build; native; contentfiles; analyzers" />
  </ItemGroup>
</Project>
EOF
cat >"$root/Clean.cs" <<'EOF'
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Consumer;

public sealed class ConsumerModule : ILauncherModule
{
    public string Id => "consumer.analyzer";

    public IReadOnlyList<ModuleCommandGroup> Groups => [new("consumer", "Consumer commands")];

    public void Configure(IModuleConfiguration configuration) =>
        configuration.AddPlugin(new PluginId("re.consumer.analyzer"), new ConsumerPlugin());
}

internal sealed class ConsumerPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) =>
        builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

[Command("re.product/consumer.hello", Summary = "Say hello.")]
internal sealed class HelloCommand : ICommand<HelloInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        HelloInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(ProductCommandResult.Success("Greeting", "Hello, " + input.Name));
}

internal sealed record HelloInput(
    [property: Argument("name", help: "Name to greet.")] string Name);
EOF

env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet restore "$root/Consumer.csproj" \
    --configfile "$root/nuget.config" \
    --packages "$root/packages" \
    --nologo >"$root/restore.log" 2>&1 || {
    cat "$root/restore.log" >&2
    exit 1
}

clean="$root/clean.log"
env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet build "$root/Consumer.csproj" \
    --configuration Release \
    --no-restore \
    --nologo >"$clean" 2>&1 || {
    printf 'analyzer package check: a clean consumer failed to build\n' >&2
    cat "$clean" >&2
    exit 1
}
grep -q 'ROOK1001' "$clean" && {
    printf 'analyzer package check: the clean consumer reported ROOK1001\n' >&2
    cat "$clean" >&2
    exit 1
}

cat >"$root/Bad.cs" <<'EOF'
using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace Consumer;

internal sealed class BadPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) =>
        builder.AddCommand<BadCommand, BadInput, ProductCommandResult>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class BadCommand : ICommand<BadInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        BadInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(ProductCommandResult.Success("Bad", "bad"));
}

internal sealed record BadInput(
    [property: Argument("value", help: "Probe value.")] string Value);
EOF

bad="$root/bad.log"
if env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet build "$root/Consumer.csproj" \
        --configuration Release \
        --no-restore \
        --nologo >"$bad" 2>&1; then
    printf 'analyzer package check: a command without [Command] built cleanly\n' >&2
    cat "$bad" >&2
    exit 1
fi
grep -q 'ROOK1001' "$bad" || {
    printf 'analyzer package check: the failing build did not report ROOK1001\n' >&2
    cat "$bad" >&2
    exit 1
}

# The package's build/ folder must also import the MSBuild check, not just the analyzer DLL. A
# direct host assembly reference is rejected by ROOK0001 before compilation needs the file.
rm -f "$root/Bad.cs"
python3 - "$root/Consumer.csproj" <<'PY'
import sys
from pathlib import Path
project = Path(sys.argv[1])
text = project.read_text()
project.write_text(text.replace(
    "</Project>",
    '  <ItemGroup>\n    <Reference Include="Re.Kernel" />\n  </ItemGroup>\n</Project>'))
PY
if env -u RL_MODULES NUGET_PACKAGES="$root/packages" \
    dotnet build "$root/Consumer.csproj" \
        --configuration Release \
        --no-restore \
        --nologo >"$root/reference.log" 2>&1; then
    printf 'analyzer package check: a direct host reference built cleanly\n' >&2
    cat "$root/reference.log" >&2
    exit 1
fi
grep -q 'ROOK0001' "$root/reference.log" || {
    printf 'analyzer package check: the failing build did not report ROOK0001\n' >&2
    cat "$root/reference.log" >&2
    exit 1
}

printf 'analyzer package check passed (Re.Module.Analyzers %s)\n' "$version"
