using Re.LauncherHost;
using System.IO.Compression;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Modules;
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
