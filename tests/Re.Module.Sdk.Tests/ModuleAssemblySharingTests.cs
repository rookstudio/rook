using FluentAssertions;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>The share/private decision must not drift between the load context and the scan-time
/// diagnostic: one predicate answers both.</summary>
public sealed class ModuleAssemblySharingTests
{
    [Theory]
    [InlineData("Re.Abi")]
    [InlineData("Re.Module.Contracts")]
    [InlineData("Re.Module.Sdk")]
    [InlineData("Respect.CommandLine")]
    [InlineData("Respect.CommandLine.Completion")]
    [InlineData("Respect.CommandLine.Process")]
    [InlineData("Spectre.Console")]
    [InlineData("SkiaSharp")]
    public void PlatformAndThirdPartyAssembliesAreShared(string name) =>
        ModuleAssemblySharing.ShouldShare(name).Should().BeTrue(name);

    [Theory]
    [InlineData("Re.Eco.Minecraft")]
    [InlineData("Re.Sample.Game")]
    [InlineData("Re.Module.Minecraft")]
    [InlineData("Re.Module.Accounts")]
    [InlineData("Re.Module.Library.Runtime")]
    [InlineData("Re.GameFamilies.Loaders")]
    [InlineData("Re.GameFamilies.Thunderstore")]
    [InlineData("Re.GameKit")]
    [InlineData("Re.Sharing")]
    [InlineData("Re.Steam")]
    public void ModuleOwnedAssembliesStayPrivate(string name)
    {
        ModuleAssemblySharing.ShouldShare(name).Should().BeFalse(name);
        ModuleAssemblySharing.IsModuleOwned(name).Should().BeTrue(name);
        ModuleAssemblySharing.IsUnclassified(name).Should().BeFalse(name);
    }

    [Fact]
    public void UnknownPlatformAssemblyIsReportedRatherThanGuessed()
    {
        ModuleAssemblySharing.IsUnclassified("Re.Future.Platform").Should().BeTrue();
        ModuleAssemblySharing.ShouldShare("Re.Future.Platform").Should().BeFalse();
    }

    [Fact]
    public void NonPlatformDependencyIsNotUnclassified() =>
        ModuleAssemblySharing.IsUnclassified("Newtonsoft.Json").Should().BeFalse();

    [Fact]
    public void LoaderWarnsAboutAnUnclassifiedPlatformAssemblyWithoutFailingTheModule()
    {
        var basePath = Path.Combine(
            Path.GetTempPath(),
            "re-sdk-sharing-tests",
            Guid.NewGuid().ToString("n"));
        var root = Path.Combine(basePath, "modules");
        var moduleDirectory = Path.Combine(root, "external-sample");
        try
        {
            Directory.CreateDirectory(moduleDirectory);
            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(moduleDirectory, Path.GetFileName(file)));
            File.WriteAllText(
                Path.Combine(moduleDirectory, "module.json"),
                """
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule"
                }
                """);
            File.WriteAllBytes(Path.Combine(moduleDirectory, "Re.Future.Platform.dll"), []);

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle();
            loaded.Warnings.Should().ContainSingle()
                .Which.Should().Contain("Re.Future.Platform");
        }
        finally
        {
            if (Directory.Exists(basePath))
                TestDirectory.Delete(basePath);
        }
    }
}
