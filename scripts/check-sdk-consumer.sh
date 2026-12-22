#!/usr/bin/env bash
# Proves the published SDK split: Re.Module.Sdk is a thin authoring/contract package with no
# host/kernel/application/UI/native implementation, Re.Module.Contracts remains the exact thin
# contract package, and consumers outside this checkout restore and compile against the local feed.
set -euo pipefail

cd "$(dirname "$0")/.."
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
version=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' src/Re.Module.Sdk/Re.Module.Sdk.csproj | head -n1)
[ -n "$version" ] || { printf 'SDK consumer check: Re.Module.Sdk has no explicit Version\n' >&2; exit 1; }
feed="${RL_SDK_FEED:-$PWD/artifacts/sdk-feed}"
mkdir -p "$feed" "$root/contracts-consumer" "$root/sdk-consumer"

for project in src/Re.Module.Contracts/Re.Module.Contracts.csproj src/Re.Module.Sdk/Re.Module.Sdk.csproj; do
  dotnet pack "$project" \
    --configuration Release \
    --output "$feed" \
    -p:Version="$version" \
    -p:PackageVersion="$version" \
    --nologo >/dev/null
done
contracts_package="$feed/Re.Module.Contracts.$version.nupkg"
sdk_package="$feed/Re.Module.Sdk.$version.nupkg"
[ -s "$contracts_package" ] && [ -s "$sdk_package" ] || {
    printf 'SDK consumer check: local packages were not produced\n' >&2
    exit 1
}

python3 - "$contracts_package" "$sdk_package" <<'PY'
import pathlib
import sys
import xml.etree.ElementTree as ET
import zipfile

contracts = pathlib.Path(sys.argv[1])
sdk = pathlib.Path(sys.argv[2])
expected_contracts = {
    "Re.Module.Contracts.dll",
    "Re.Abi.dll",
    "Re.Contracts.Commands.dll",
    "Re.Contracts.Games.dll",
    "Re.Vocab.Core.dll",
    "Re.Kernel.Contracts.dll",
}
forbidden_impl = {
    "Re.Accounts.dll",
    "Re.Application.dll",
    "Re.Host.dll",
    "Re.Kernel.dll",
    "Re.Platform.Local.dll",
    "Re.Product.dll",
    "Re.Cli.dll",
    "Re.Cli.UiKit.dll",
    "Re.GameKit.dll",
    "Re.Modules.dll",
    "Re.Steam.dll",
    "SkiaSharp.dll",
    "Spectre.Console.dll",
    "Microsoft.Data.Sqlite.dll",
}
with zipfile.ZipFile(contracts) as archive:
    names = archive.namelist()
    actual = {
        pathlib.PurePosixPath(name).name
        for name in names
        if name.startswith("lib/net10.0/") and name.endswith(".dll")
    }
    if actual != expected_contracts:
        print(
            "contracts package lib set changed:\n"
            f"  expected: {sorted(expected_contracts)}\n"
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
        print(f"contracts package depends on implementation packages: {found}", file=sys.stderr)
        raise SystemExit(1)

with zipfile.ZipFile(sdk) as archive:
    names = archive.namelist()
    sdk_libs = {
        pathlib.PurePosixPath(name).name
        for name in names
        if name.startswith("lib/net10.0/") and name.endswith(".dll")
    }
    if "Re.Module.Sdk.dll" not in sdk_libs:
        print("sdk package is missing Re.Module.Sdk.dll", file=sys.stderr)
        raise SystemExit(1)
    leaked = sorted(sdk_libs & forbidden_impl)
    if leaked:
        print(f"sdk package must be thin but bundles host implementation DLLs: {leaked}", file=sys.stderr)
        raise SystemExit(1)
    nuspec = next(name for name in names if name.endswith(".nuspec"))
    root = ET.fromstring(archive.read(nuspec))
    dependencies = [
        element.attrib.get("id", "")
        for element in root.iter()
        if element.tag.endswith("dependency")
    ]
    if "Re.Module.Contracts" not in dependencies:
        print(f"sdk package must depend on Re.Module.Contracts, got {dependencies}", file=sys.stderr)
        raise SystemExit(1)
    forbidden = ("SkiaSharp", "Spectre", "Microsoft.Data.Sqlite", "SQLitePCLRaw")
    found = [
        dependency
        for dependency in dependencies
        for token in forbidden
        if dependency.startswith(token)
    ]
    if found:
        print(f"sdk package depends on implementation packages: {found}", file=sys.stderr)
        raise SystemExit(1)
PY

write_nuget_config() {
  cat >"$1/NuGet.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-sdk" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local-sdk">
      <package pattern="Re.Module.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF
}

write_nuget_config "$root/sdk-consumer"
write_nuget_config "$root/contracts-consumer"

cat >"$root/sdk-consumer/Consumer.csproj" <<EOF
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
cat >"$root/sdk-consumer/SdkConsumer.cs" <<'EOF'
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace SdkConsumer;

public sealed class ThinModule : ILauncherModule
{
    public string Id => "sdk.consumer.thin";
    public IReadOnlyList<ModuleCommandGroup> Groups => [new("sdk", "Thin SDK consumer")];
    public void Configure(IModuleConfiguration configuration) =>
        configuration.AddPlugin(new PluginId("sdk.consumer"), new ThinPlugin());
}

internal sealed class ThinPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint(
            new ExtensionPointContractDeclaration(
                new ExtensionPointContract(
                    new ExtensionPointId("sdk/consumer@1"),
                    "sdk/consumer-contract@1",
                    Version: 1),
                ["echo"]),
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));
        builder.Contribute(
            new ExtensionPointId("sdk/consumer@1"),
            new ExtensionContractContribution(
                "{\"name\":\"sdk.consumer\",\"kind\":\"example\"}",
                HandleAsync),
            new ContributionMeta(0, "Thin SDK consumer provider") { Id = "example-provider" });
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private static ValueTask<ExtensionOperationReply> HandleAsync(
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(operation, "echo", StringComparison.Ordinal))
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "sdk.operation-unknown", "Unknown operation."));
        }
        try
        {
            using var document = JsonDocument.Parse(request, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ValueTask.FromResult(ExtensionOperationReply.Failure(
                    "sdk.request-invalid", "Expected a JSON object."));
            }
        }
        catch (JsonException)
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "sdk.request-invalid", "Expected strict JSON."));
        }
        return ValueTask.FromResult(ExtensionOperationReply.Success(request));
    }
}

public static class ContractProbe
{
    public static string Version => ModuleContract.Version.ToString();
    public static IReadOnlyList<ModuleCommandGroup> Groups => [new("sdk", "Thin SDK consumer")];

    public static IExtensionContractPoint Resolve(IExtensionContractRuntime runtime) =>
        runtime.Resolve(new ExtensionPointId("sdk/consumer@1"));

    public static ValueTask<ExtensionOperationReply> InvokeAsync(
        IExtensionContractRuntime runtime,
        string contributionId,
        CancellationToken ct = default) =>
        runtime.InvokeAsync(
            new ExtensionPointId("sdk/consumer@1"),
            contributionId,
            "echo",
            Encoding.UTF8.GetBytes("{\"name\":\"sdk\"}"),
            ct);
}
EOF

cat >"$root/contracts-consumer/Consumer.csproj" <<EOF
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
cat >"$root/contracts-consumer/ContractsConsumer.cs" <<'EOF'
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
    public IReadOnlyList<ModuleCommandGroup> Groups => [new("contracts", "Contracts consumer")];
    public void Configure(IModuleConfiguration configuration)
    {
        configuration.AddPlugin(new PluginId("contracts.consumer"), new ContractsPlugin());
        configuration.AddGame(new ContractsReadiness());
        configuration.AddAccountProvider(new ContractsProvider());
        configuration.AddShareGame(new ContractsShareGame());
    }
}

internal sealed class ContractsPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint(
            new ExtensionPointContractDeclaration(
                new ExtensionPointContract(
                    new ExtensionPointId("contracts/example@1"),
                    "contracts/example-contract@1",
                    Version: 1),
                ["echo"]),
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));
        builder.Contribute(
            new ExtensionPointId("contracts/example@1"),
            new ExtensionContractContribution(
                "{\"name\":\"contracts.consumer\",\"kind\":\"example\"}",
                (operation, request, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(
                        string.Equals(operation, "echo", StringComparison.Ordinal)
                            ? ExtensionOperationReply.Success(request)
                            : ExtensionOperationReply.Failure(
                                "contracts.operation-unknown", "Unknown operation."));
                }),
            new ContributionMeta(0, "Contracts consumer provider") { Id = "example-provider" });
        builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();
    }
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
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
        Task.FromResult(new GameStatus("eco:contracts", "Contracts", true, "ready", []));
}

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
    public Task<AccountLoginResult> LoginAsync(AccountLoginRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<AccountLoginResult> RefreshAsync(Account account, AccountCredential current, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

internal sealed class ContractsShareGame : IShareGame
{
    public string GameId => "contracts-game";
    public string DisplayName => "Contracts game";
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

internal static class SurfaceProbe
{
    internal static void Touch(ModuleOptions options, OperationProgress progress, Account account) =>
        _ = (options, progress, account);
}
EOF

dotnet restore "$root/sdk-consumer/Consumer.csproj" \
  --configfile "$root/sdk-consumer/NuGet.config" \
  --packages "$root/sdk-packages" \
  --nologo
dotnet build "$root/sdk-consumer/Consumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -v:minimal

dotnet restore "$root/contracts-consumer/Consumer.csproj" \
  --configfile "$root/contracts-consumer/NuGet.config" \
  --packages "$root/contracts-packages" \
  --nologo
dotnet build "$root/contracts-consumer/Consumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -v:minimal

printf 'SDK consumer check passed (thin Re.Module.Sdk %s from %s)\n' "$version" "$feed"
printf 'Contracts consumer check passed (Re.Module.Contracts %s from %s)\n' "$version" "$feed"
