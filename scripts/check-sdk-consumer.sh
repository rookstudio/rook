#!/usr/bin/env bash
# Proves the published SDK package is self-contained: a consumer outside the repository builds
# against Re.Module.Sdk alone, with no project reference and no access to the host assemblies.
set -euo pipefail

cd "$(dirname "$0")/.."

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
version="0.0.0-sdkcheck.$(date +%s%N)"
feed="$root/feed"
consumer="$root/consumer"
mkdir -p "$feed" "$consumer"

dotnet pack src/Re.Module.Sdk/Re.Module.Sdk.csproj \
  --configuration Release \
  --output "$feed" \
  -p:MinVerSkip=true \
  -p:Version="$version" \
  -p:PackageVersion="$version" \
  --nologo >/dev/null

cat >"$consumer/Consumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Re.Module.Sdk" Version="$version" />
  </ItemGroup>
</Project>
EOF

cat >"$consumer/ConsumerModule.cs" <<'EOF'
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Consumer;

public sealed class ConsumerModule : ILauncherModule
{
    public string Id => "sdk-consumer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("consumer", "SDK consumer", 500),
    ];

    public void Register(IModuleBuilder builder) =>
        builder.AddPlugin(new PluginId("sdk.consumer"), new ConsumerPlugin());
}

[Command("re.product/consumer.hello", Summary = "Prove the bundled command contracts")]
public sealed class HelloCommand
{
    public ProductCommandResult Result { get; } =
        ProductCommandResult.Success("Command", "bundled");
}

internal sealed class ConsumerPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
EOF

dotnet build "$consumer/Consumer.csproj" \
  --configuration Release \
  --nologo \
  -v:minimal \
  -p:RestoreSources="$feed" \
  -p:RestoreIgnoreFailedSources=true

printf 'SDK consumer check passed\n'
