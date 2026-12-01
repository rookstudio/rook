using FluentAssertions;
using Re.Modules;

namespace Re.Module.Sdk.Tests;

/// <summary>The scaffold is part of the contract: a generated tree must carry a valid manifest, a
/// project reference that builds in this checkout and tests that exercise the real host.</summary>
public sealed class ModuleTemplateTests
{
    [Fact]
    public void CreatesALoadableShapeWithoutOverwriting()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var contracts = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "../../../../../src/Re.Module.Contracts"));
            var testing = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "../../../../../src/Re.Module.Testing"));
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts,
                TestingProject: testing));

            result.ModuleId.Should().Be("acme-game");
            result.Group.Should().Be("game");
            result.EntryType.Should().Be("Acme.Game.GameModule");
            result.Files.Should().HaveCount(7);
            result.Files.Should().Contain(path => path.EndsWith("ModuleHostTests.cs", StringComparison.Ordinal));
            File.Exists(result.Project).Should().BeTrue();
            File.Exists(result.TestProject).Should().BeTrue();

            var manifest = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(result.Root, "module.json"))).RootElement;
            manifest.GetProperty("id").GetString().Should().Be("acme-game");
            manifest.GetProperty("assembly").GetString().Should().Be("Acme.Game.dll");
            manifest.GetProperty("entry").GetString().Should().Be("Acme.Game.GameModule");
            manifest.GetProperty("minHostApi").GetInt32()
                .Should().Be(ModuleTemplate.MinimumHostApi);
            manifest.GetProperty("schemaVersion").GetInt32().Should().Be(1);
            manifest.GetProperty("capabilities").EnumerateArray()
                .Select(item => item.GetString())
                .Should().Contain("example:hello");

            var project = File.ReadAllText(result.Project);
            project.Should().Contain("Re.Module.Contracts.csproj");
            project.Should().Contain("Re.Abi.csproj");
            project.Should().Contain("Re.Contracts.Commands.csproj");
            project.Should().NotContain("Re.Product.csproj");
            project.Should().Contain("<Compile Remove=\"tests/**/*.cs\" />");
            File.ReadAllText(result.TestProject)
                .Should().Contain("Re.Module.Testing.csproj");

            var duplicate = () => ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts,
                TestingProject: testing));
            duplicate.Should().Throw<IOException>();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DefaultScaffoldUsesConformanceOnly()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "../../../../../src/Re.Module.Contracts"));
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts));

            result.Files.Should().NotContain(path => path.EndsWith("ModuleHostTests.cs", StringComparison.Ordinal));
            File.ReadAllText(result.TestProject).Should().NotContain("Re.Module.Testing");
            File.ReadAllText(Path.Combine(result.Root, "tests", "Acme.Game.Tests", "ModuleTests.cs"))
                .Should().Contain("ModuleConformance.Inspect");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DefaultScaffoldReferencesThePublicContractsPackage()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root));

            File.ReadAllText(result.Project).Should().Contain(
                $"<PackageReference Include=\"Re.Module.Contracts\" Version=\"{ModuleTemplate.DefaultContractsVersion}\" />");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("2Acme")]
    [InlineData("Acme..Game")]
    [InlineData("Acme Game")]
    [InlineData("class")]
    public void RejectsInvalidProjectNames(string name)
    {
        var create = () => ModuleTemplate.Create(new ModuleTemplateRequest(
            name, OutputDirectory: Path.GetTempPath()));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void RejectsUnknownProjectReferences()
    {
        var create = () => ModuleTemplate.Create(new ModuleTemplateRequest(
            "Acme.Game",
            OutputDirectory: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n")),
            ContractsProject: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n"))));

        create.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void UsesPackageReferencesWhenNoProjectIsSupplied()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsVersion: "9.9.9",
                TestingVersion: "8.8.8"));

            File.ReadAllText(result.Project)
                .Should().Contain("Include=\"Re.Module.Contracts\" Version=\"9.9.9\"");
            File.ReadAllText(result.TestProject)
                .Should().Contain("Include=\"Re.Module.Testing\" Version=\"8.8.8\"");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
