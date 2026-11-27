#!/usr/bin/env bash
# Proves the published SDK package is self-contained: a consumer outside the repository builds
# against Re.Module.Sdk alone, with no project reference and no access to the host assemblies.
set -euo pipefail

cd "$(dirname "$0")/.."

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
version=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' \
  src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -n1)
[ -n "$version" ] || {
    printf 'SDK consumer check: Re.Module.Sdk has no explicit Version\n' >&2
    exit 1
}
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
consumer="$root/consumer"
mkdir -p "$feed" "$consumer"

# Publish the exact package version this tree declares, not an ephemeral version that can never be
# restored again. The consumer below restores that same version from the local feed.
dotnet pack src/Re.Module.Sdk/Re.Module.Sdk.csproj \
  --configuration Release \
  --output "$feed" \
  -p:MinVerSkip=true \
  -p:Version="$version" \
  -p:PackageVersion="$version" \
  --nologo >/dev/null
[ -f "$feed/Re.Module.Sdk.$version.nupkg" ] || {
    printf 'SDK consumer check: package Re.Module.Sdk.%s.nupkg was not produced\n' "$version" >&2
    exit 1
}

cat >"$consumer/NuGet.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-sdk" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local-sdk">
      <package pattern="Re.Module.Sdk" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF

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

dotnet restore "$consumer/Consumer.csproj" \
  --configfile "$consumer/NuGet.config" \
  --packages "$root/packages" \
  --no-cache \
  --nologo
dotnet build "$consumer/Consumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -v:minimal

printf 'SDK consumer check passed (Re.Module.Sdk %s from %s)\n' "$version" "$feed"
