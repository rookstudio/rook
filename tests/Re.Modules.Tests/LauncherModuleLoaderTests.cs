using FluentAssertions;
using Re.Module.Sdk;
using Re.Sample.ExternalModule;

namespace Re.Modules.Tests;

/// <summary>Permissive trust still admits an unsigned module, and the loader exposes the contract
/// version it admitted alongside the one game-status list every module contributes to.</summary>
public sealed class LauncherModuleLoaderTests
{
    [Fact]
    public void PermissiveTrust_LoadsAnUnsignedModule()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);

        var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices());

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle().Which.Verification
            .Should().Be(ModuleVerification.Unsigned);
        loaded.Games.Should().BeEmpty();
        loaded.Modules[0].ContractVersion.Should().Be(Re.Module.Sdk.ModuleContract.Version);
        loaded.Modules[0].ContractAssemblyVersion.Should().Be("2.0.0.0");
    }

    [Fact]
    public void GameModuleWithoutAGameStatusIsDiagnosedAsAddGame()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var manifestPath = Path.Combine(moduleDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["kind"] = "game";
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices());

        loaded.Games.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("AddGame", StringComparison.Ordinal)
            && !error.Contains("AddReadiness", StringComparison.Ordinal)
            && !error.Contains("AddLauncherGame", StringComparison.Ordinal));
    }

    private static void CopySample(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), overwrite: true);
        }
    }
}
