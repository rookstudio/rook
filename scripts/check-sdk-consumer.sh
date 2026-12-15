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
  -p:Version="$version" \
  -p:PackageVersion="$version" \
  --nologo >/dev/null
[ -f "$feed/Re.Module.Sdk.$version.nupkg" ] || {
    printf 'SDK consumer check: package Re.Module.Sdk.%s.nupkg was not produced\n' "$version" >&2
    exit 1
}

python3 - "$feed/Re.Module.Sdk.$version.nupkg" <<'PY'
import pathlib
import sys
import zipfile

with zipfile.ZipFile(pathlib.Path(sys.argv[1])) as archive:
    bundled = {pathlib.PurePosixPath(name).name for name in archive.namelist()}
if "Re.Steam.dll" in bundled:
    print("SDK consumer check: Re.Steam.dll must not be bundled in Re.Module.Sdk", file=sys.stderr)
    raise SystemExit(1)
if "Re.GameKit.dll" not in bundled:
    print("SDK consumer check: Re.GameKit.dll is missing from Re.Module.Sdk", file=sys.stderr)
    raise SystemExit(1)
PY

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
using Re.Accounts;
using Re.Application;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.Contracts.Games;
using Re.GameKit;
using Re.Host;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Consumer;

public sealed class ConsumerModule : ILauncherModule
{
    public string Id => "sdk-consumer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("consumer", "SDK consumer", 500),
    ];

    public void Register(IModuleBuilder builder)
    {
        builder.AddPlugin(new PluginId("sdk.consumer"), new ConsumerPlugin());
        builder.AddAccountProvider(new ConsumerProvider());
        builder.AddShareGame(new ConsumerShareGame());
    }
}

/// <summary>Compile-time proof that the package exposes the whole supported surface.</summary>
internal static class SurfaceProbe
{
    internal static void Touch(
        ProductPaths paths,
        ModuleOptions options,
        OperationProgress progress,
        Theme theme,
        PluginHost host,
        LaunchWorkflow launch,
        Account account,
        Effect effect,
        GameDefinition game,
        DaemonRequest request,
        ArchiveLimits archiveLimits,
        ConfinedFileSet confined) =>
        _ = (paths, options, progress, theme, host, launch, account, effect, game, request,
            archiveLimits, confined);
}

internal sealed class ConsumerProvider : IAccountProvider
{
    public string Id => "consumer-provider";
    public string DisplayName => "Consumer provider";
    public IReadOnlyCollection<string> Capabilities => ["consumer:login"];
    public Task<AccountLoginResult> LoginAsync(AccountLoginRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<AccountLoginResult> RefreshAsync(Account account, AccountCredential current, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

internal sealed class ConsumerShareGame : IShareGame
{
    public string GameId => "consumer-game";
    public string DisplayName => "Consumer game";
    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);
    public Task<ShareCapture> CaptureAsync(ShareCaptureRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<SharePreview> PreviewAsync(SharePreviewRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<ShareApplyResult> ApplyAsync(ShareApplyRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<string?> FingerprintAsync(string localTargetId, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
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

# Restore only the host RID. Without it NuGet fetches native assets for every platform the
# SkiaSharp dependency ships (including an ~86 MB Win32 archive) and the clean restore is both
# slow and the most network-fragile step in the gate.
consumer_rid=${RL_SDK_CONSUMER_RID:-$(dotnet --info | awk '/^ RID:/{print $2; exit}')}
[ -n "$consumer_rid" ] || { printf 'SDK consumer check: could not read the host RID\n' >&2; exit 1; }

dotnet restore "$consumer/Consumer.csproj" \
  --configfile "$consumer/NuGet.config" \
  --packages "$root/packages" \
  --nologo \
  -p:RuntimeIdentifier="$consumer_rid"
dotnet build "$consumer/Consumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -v:minimal \
  -p:RuntimeIdentifier="$consumer_rid"

# The contracts package is the compile surface for modules that never open a kernel workspace or
# render terminal UI. Pack it from the same tree and prove two things separately: the archive
# carries no implementation assemblies or native dependencies, and the sample module shape builds
# against that archive alone.
dotnet pack src/Re.Module.Contracts/Re.Module.Contracts.csproj \
  --configuration Release \
  --output "$feed" \
  -p:Version="$version" \
  -p:PackageVersion="$version" \
  --nologo >/dev/null
contracts_package="$feed/Re.Module.Contracts.$version.nupkg"
[ -f "$contracts_package" ] || {
    printf 'SDK consumer check: package Re.Module.Contracts.%s.nupkg was not produced\n' "$version" >&2
    exit 1
}

python3 - "$contracts_package" <<'PY'
import pathlib
import sys
import xml.etree.ElementTree as ET
import zipfile

package = pathlib.Path(sys.argv[1])
expected = {
    "Re.Module.Contracts.dll",
    "Re.Abi.dll",
    "Re.Contracts.Commands.dll",
    "Re.Contracts.Games.dll",
    "Re.Vocab.Core.dll",
    "Re.Kernel.Contracts.dll",
}
with zipfile.ZipFile(package) as archive:
    names = archive.namelist()
    actual = {
        pathlib.PurePosixPath(name).name
        for name in names
        if name.startswith("lib/net10.0/") and name.endswith(".dll")
    }
    if actual != expected:
        print(
            "contracts package lib set changed:\n"
            f"  expected: {sorted(expected)}\n"
            f"  actual:   {sorted(actual)}",
            file=sys.stderr,
        )
        raise SystemExit(1)
    nuspec = next(name for name in names if name.endswith(".nuspec"))
    root = ET.fromstring(archive.read(nuspec))
    dependencies = [
        element.attrib.get("id", "")
        for element in root.iter()
        if element.tag.endswith("dependency")
    ]
    forbidden = ("SkiaSharp", "Spectre", "Microsoft.Data.Sqlite", "SQLitePCLRaw")
    found = [
        dependency
        for dependency in dependencies
        for token in forbidden
        if dependency.startswith(token)
    ]
    if found:
        print(
            f"contracts package depends on implementation packages: {found}",
            file=sys.stderr,
        )
        raise SystemExit(1)
PY

contracts_consumer="$root/contracts-consumer"
mkdir -p "$contracts_consumer"
cat >"$contracts_consumer/NuGet.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-sdk" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local-sdk">
      <package pattern="Re.Module.Contracts" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF

cat >"$contracts_consumer/Consumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Re.Module.Contracts" Version="$version" />
  </ItemGroup>
</Project>
EOF

cat >"$contracts_consumer/ContractsModule.cs" <<'EOF'
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace ContractsConsumer;

public sealed class ContractsModule : ILauncherModule
{
    public string Id => "contracts-consumer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("contracts", "Contracts consumer", 500),
    ];

    public void Register(IModuleBuilder builder)
    {
        builder.AddPlugin(new PluginId("contracts.consumer"), new ContractsPlugin());
        builder.AddGame(new ContractsReadiness());
        builder.AddAccountProvider(new ContractsProvider());
        builder.AddShareGame(new ContractsShareGame());
    }
}

internal sealed class ContractsPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) =>
        builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

public interface IContractsOperations : IProductOperations;

[Command("re.product/contracts.hello", Summary = "Prove the contracts surface")]
public sealed class HelloCommand(IContractsOperations service)
    : ProductCommand<IContractsOperations, HelloInput>(service, "contracts.hello");

public sealed record HelloInput(
    [property: Argument("name", help: "Name to greet.")] string Name);

internal sealed class ContractsReadiness : IGameStatus
{
    public string Id => "eco:contracts";
    public string DisplayName => "Contracts";
    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            "eco:contracts", "Contracts", true, "ready", []));
}

/// <summary>Proves the thin contracts package can build the mandatory game status page.</summary>
internal static class ContractsPage
{
    internal static FetchView Build() =>
        ProductPresentation.Fetch(
            "Contracts",
            new FetchEmblem("Contracts", "contracts"),
            [new FetchSection("State", [ProductPresentation.Fact(FetchIcon.Installed, "Installed", "yes")])],
            next: "rl contracts status");
}

internal sealed class ContractsProvider : IAccountProvider
{
    public string Id => "contracts-provider";
    public string DisplayName => "Contracts provider";
    public IReadOnlyCollection<string> Capabilities => ["consumer:login"];
    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<AccountLoginResult> RefreshAsync(
        Account account, AccountCredential current, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

internal sealed class ContractsShareGame : IShareGame
{
    public string GameId => "contracts-game";
    public string DisplayName => "Contracts game";
    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);
    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<string?> FingerprintAsync(
        string localTargetId, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

internal static class SurfaceProbe
{
    internal static void Touch(
        ModuleOptions options,
        OperationProgress progress,
        Account account) =>
        _ = (options, progress, account);
}
EOF

dotnet restore "$contracts_consumer/Consumer.csproj" \
  --configfile "$contracts_consumer/NuGet.config" \
  --packages "$root/contracts-packages" \
  --nologo
dotnet build "$contracts_consumer/Consumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -v:minimal

printf 'SDK consumer check passed (Re.Module.Sdk %s from %s)\n' "$version" "$feed"
printf 'Contracts consumer check passed (Re.Module.Contracts %s from %s)\n' "$version" "$feed"
