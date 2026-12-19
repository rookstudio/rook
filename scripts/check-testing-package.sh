#!/usr/bin/env bash
# Proves the package-only path for the module test host: a consumer outside this checkout restores
# Re.Module.Testing from the local SDK feed, starts the real ModuleTestHost and reads IHostInfo.
set -euo pipefail

cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -1)
[ -n "$version" ] || { printf 'testing package check: SDK has no explicit Version\n' >&2; exit 1; }
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
for package in Re.Module.Sdk Re.Module.Testing; do
    [ -s "$feed/$package.$version.nupkg" ] || {
        printf 'testing package check: %s is missing; run scripts/pack-sdk.sh first\n' \
            "$feed/$package.$version.nupkg" >&2
        exit 1
    }
done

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
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Re.Module.Testing" Version="$version" />
  </ItemGroup>
</Project>
EOF
cat >"$root/Program.cs" <<'EOF'
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;

await using var host = await ModuleTestHost.StartAsync(new EmptyModule());
var info = host.Services.Require<IHostInfo>();
Console.WriteLine($"product={info.ProductData}");
Console.WriteLine($"daemon={info.IsDaemon}");

public sealed class EmptyModule : ILauncherModule
{
    public string Id => "consumer.empty";
    public IReadOnlyList<ModuleCommandGroup> Groups => [];
    public void Configure(IModuleConfiguration builder) { }
}
EOF

output="$root/output.log"
if ! (cd "$root" && HOME="$root/home" DOTNET_CLI_HOME="$root/dotnet" \
    NUGET_PACKAGES="$root/packages" dotnet run --nologo) >"$output" 2>&1; then
    cat "$output" >&2
    exit 1
fi
grep -q '^product=' "$output" || {
    printf 'testing package check: the test host did not expose IHostInfo\n' >&2
    cat "$output" >&2
    exit 1
}
grep -q '^daemon=False$' "$output" || {
    printf 'testing package check: the test host reported an unexpected daemon flag\n' >&2
    cat "$output" >&2
    exit 1
}
printf 'testing package check passed (Re.Module.Testing %s)\n' "$version"
