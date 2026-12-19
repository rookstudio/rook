using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;
using Re.Modules;
using Re.Modules.Assets;
using Re.Modules.Management;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class AssetCommandTests
{
    [Fact]
    public async Task InstallListApplyCurrentRemoveGoThroughTheCommandSurface()
    {
        var directory = Directory.CreateTempSubdirectory("rl-asset-cli-");
        try
        {
            var archive = Path.Combine(directory.FullName, "night.zip");
            CreateZip(
                archive,
                ("assets.json", """
                    {"schemaVersion":1,"id":"theme.night","version":"1.0.0","kind":"theme",
                     "displayName":"Night","entry":"theme.json"}
                    """),
                ("theme.json", """{"colors":{"primary":"#7CE7A0"}}"""));
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
            host.AddPlugin(
                AssetManagementPlugin.Id,
                new AssetManagementPlugin(deployment),
                TrustLevel.Trusted);
            await host.BuildAsync();

            var digest = await Sha256Async(archive);
            var installed = await Dispatch<AssetInstallInput>(
                host, "re.modules/asset.install", new AssetInstallInput(archive, digest));
            installed.Succeeded.Should().BeTrue(installed.Error?.Message);

            var listed = await Dispatch<AssetListInput>(
                host, "re.modules/asset.list", new AssetListInput());
            listed.Succeeded.Should().BeTrue();

            var applied = await Dispatch<AssetApplyInput>(
                host, "re.modules/asset.apply", new AssetApplyInput("theme.night"));
            applied.Succeeded.Should().BeTrue(applied.Error?.Message);

            var inventory = await Dispatch<AssetListInput>(host, "re.modules/asset.list", new AssetListInput());
            var table = ((IRichlyPresentable)inventory).Present().Sections.OfType<TableSection>().Single();
            table.Rows.Single().Select(cell => cell.Text).Should().Equal("Night", "theme.night", "theme", "1.0.0", "active");

            var current = await Dispatch<AssetCurrentInput>(
                host, "re.modules/asset.current", new AssetCurrentInput());
            current.Succeeded.Should().BeTrue();

            var removed = await Dispatch<AssetRemoveInput>(
                host, "re.modules/asset.remove", new AssetRemoveInput("theme.night"));
            removed.Succeeded.Should().BeTrue(removed.Error?.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task JsonAssetCommandsUseNamedPayloadsThroughTheCli()
    {
        var directory = Directory.CreateTempSubdirectory("rl-asset-json-");
        try
        {
            var archive = Path.Combine(directory.FullName, "night.zip");
            CreateZip(
                archive,
                ("assets.json", """
                    {"schemaVersion":1,"id":"theme.night","version":"1.0.0","kind":"theme",
                     "displayName":"Night","entry":"theme.json"}
                    """),
                ("theme.json", """{"colors":{"primary":"#7CE7A0"}}"""));
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var harness = await SurfaceFixture.BuildCliAsync(
                SurfaceFixture.ConfigDir(),
                (AssetManagementPlugin.Id,
                    new AssetManagementPlugin(deployment),
                    TrustLevel.Trusted));
            var digest = await Sha256Async(archive);

            var installed = await harness.RunAsync(
                ["--json", "asset", "install", archive, "--sha256", digest]);
            installed.Exit.Should().Be(0, installed.Written);
            using (var document = JsonDocument.Parse(installed.Written.Trim()))
            {
                var data = document.RootElement.GetProperty("data");
                data.GetProperty("id").GetString().Should().Be("theme.night");
                data.GetProperty("version").GetString().Should().Be("1.0.0");
                data.GetProperty("kind").GetString().Should().Be("theme");
                data.GetProperty("displayName").GetString().Should().Be("Night");
                data.GetProperty("payloadJson").GetString().Should().Contain("primary");
            }

            var listed = await harness.RunAsync(["--json", "asset", "list"]);
            listed.Exit.Should().Be(0, listed.Written);
            using (var document = JsonDocument.Parse(listed.Written.Trim()))
            {
                var data = document.RootElement.GetProperty("data");
                data.GetProperty("assets").EnumerateArray().Single()
                    .GetProperty("id").GetString().Should().Be("theme.night");
                data.GetProperty("current").ValueKind.Should().Be(JsonValueKind.Null);
            }

            var applied = await harness.RunAsync(["--json", "asset", "apply", "theme.night"]);
            applied.Exit.Should().Be(0, applied.Written);
            using (var document = JsonDocument.Parse(applied.Written.Trim()))
            {
                document.RootElement.GetProperty("data").GetProperty("id").GetString()
                    .Should().Be("theme.night");
            }

            var current = await harness.RunAsync(["--json", "asset", "current"]);
            current.Exit.Should().Be(0, current.Written);
            using (var document = JsonDocument.Parse(current.Written.Trim()))
            {
                document.RootElement.GetProperty("data").GetProperty("current")
                    .GetProperty("id").GetString().Should().Be("theme.night");
            }

            var removed = await harness.RunAsync(["--json", "asset", "remove", "theme.night"]);
            removed.Exit.Should().Be(0, removed.Written);
            using (var document = JsonDocument.Parse(removed.Written.Trim()))
            {
                var data = document.RootElement.GetProperty("data");
                data.GetProperty("id").GetString().Should().Be("theme.night");
                data.GetProperty("removed").GetBoolean().Should().BeTrue();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ASubstitutedDigestIsRefusedBeforeTheArchiveIsAdmitted()
    {
        var directory = Directory.CreateTempSubdirectory("rl-asset-cli-");
        try
        {
            var archive = Path.Combine(directory.FullName, "night.zip");
            CreateZip(
                archive,
                ("assets.json", """
                    {"schemaVersion":1,"id":"theme.night","version":"1.0.0","kind":"theme",
                     "displayName":"Night","entry":"theme.json"}
                    """),
                ("theme.json", """{"colors":{"primary":"#7CE7A0"}}"""));
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
            host.AddPlugin(
                AssetManagementPlugin.Id,
                new AssetManagementPlugin(deployment),
                TrustLevel.Trusted);
            await host.BuildAsync();

            var result = await Dispatch<AssetInstallInput>(
                host,
                "re.modules/asset.install",
                new AssetInstallInput(archive, new string('0', 64)));

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Should().Be("asset.digest-mismatch");
            Directory.Exists(deployment.AssetRoot).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DiagnosticsPackInstallsListsRefusesApplyAndRemoves()
    {
        var directory = Directory.CreateTempSubdirectory("rl-asset-diag-");
        try
        {
            var archive = Path.Combine(directory.FullName, "rules.zip");
            CreateZip(
                archive,
                ("assets.json", """
                    {"schemaVersion":1,"id":"library.diagnostics","version":"1.0.0",
                     "kind":"diagnostics","displayName":"Library rules","entry":"rules.json"}
                    """),
                ("rules.json", """
                    {"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"library.diagnostics",
                     "version":"1.0.0","displayName":"Library rules","namespace":"library",
                     "gameIds":["eco:example"],
                     "rules":[{"id":"log.boom","severity":"error","title":"Boom","detail":"Boom detail",
                       "match":[{"all":[{"literal":"BOOM"}]}]}]}
                    """));
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
            host.AddPlugin(
                AssetManagementPlugin.Id,
                new AssetManagementPlugin(deployment),
                TrustLevel.Trusted);
            await host.BuildAsync();

            var installed = await Dispatch<AssetInstallInput>(
                host,
                "re.modules/asset.install",
                new AssetInstallInput(archive, await Sha256Async(archive)));
            installed.Succeeded.Should().BeTrue(installed.Error?.Message);

            var listed = await Dispatch<AssetListInput>(
                host, "re.modules/asset.list", new AssetListInput());
            listed.Succeeded.Should().BeTrue();

            var applied = await Dispatch<AssetApplyInput>(
                host, "re.modules/asset.apply",
                new AssetApplyInput("library.diagnostics"));
            applied.Succeeded.Should().BeFalse();
            applied.Error!.Code.Should().Be(AssetPackageErrorCodes.NotApplicable);
            File.Exists(Path.Combine(deployment.AssetRoot, "current.json")).Should().BeFalse();

            var current = await Dispatch<AssetCurrentInput>(
                host, "re.modules/asset.current", new AssetCurrentInput());
            current.Succeeded.Should().BeTrue();
            current.Payload.Should().BeOfType<AssetCurrentView>().Which.Current.Should().BeNull();

            var removed = await Dispatch<AssetRemoveInput>(
                host, "re.modules/asset.remove", new AssetRemoveInput("library.diagnostics"));
            removed.Succeeded.Should().BeTrue(removed.Error?.Message);
            Directory.Exists(Path.Combine(deployment.AssetRoot, "library.diagnostics")).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Task<ProductCommandResult> Dispatch<TInput>(
        PluginHost host,
        string command,
        TInput input) =>
        host.DispatchAsync<TInput, ProductCommandResult>(
            AssetManagementPlugin.Id,
            new CommandId(command),
            input);

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }
}
