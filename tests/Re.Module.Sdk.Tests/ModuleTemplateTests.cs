using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Modules;
using Re.Sample.ExternalModule;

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
            result.Group.Should().Be("acme-game");
            result.EntryType.Should().Be("Acme.Game.GameModule");
            result.Files.Should().HaveCount(9);
            result.Files.Should().Contain(path => path.EndsWith("ModuleHostTests.cs", StringComparison.Ordinal));
            File.Exists(result.Project).Should().BeTrue();
            File.Exists(result.TestProject).Should().BeTrue();
            File.Exists(Path.Combine(result.Root, "AGENTS.md")).Should().BeTrue();
            File.ReadAllText(Path.Combine(result.Root, "AGENTS.md"))
                .Should().Contain("Non-negotiables")
                .And.Contain("sandbox.grants.json");
            var grantsPath = Path.Combine(result.Root, "sandbox.grants.json");
            File.Exists(grantsPath).Should().BeTrue();
            File.ReadAllText(grantsPath).Should().Be("{\n  \"schemaVersion\": 1\n}\n");
            using (var grants = System.Text.Json.JsonDocument.Parse(File.ReadAllText(grantsPath)))
            {
                grants.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
            }

            var manifest = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(result.Root, "module.json"))).RootElement;
            manifest.GetProperty("id").GetString().Should().Be("acme-game");
            manifest.GetProperty("assembly").GetString().Should().Be("Acme.Game.dll");
            manifest.GetProperty("entry").GetString().Should().Be("Acme.Game.GameModule");
            manifest.GetProperty("minHostApi").GetInt32()
                .Should().Be(ModuleTemplate.MinimumHostApi);
            manifest.GetProperty("schemaVersion").GetInt32().Should().Be(5);
            manifest.GetProperty("distribution").GetString().Should().Be("registry");
            manifest.GetProperty("capabilities").EnumerateArray()
                .Select(item => item.GetString())
                .Should().Contain("example:hello");
            var game = manifest.GetProperty("contributes").GetProperty("games")
                .EnumerateArray().Should().ContainSingle().Subject;
            game.GetProperty("id").GetString().Should().Be("eco:acme-game");
            game.GetProperty("name").GetString().Should().Be("Acme.Game");
            game.GetProperty("roots").EnumerateArray().Select(root => root.GetString())
                .Should().Equal(result.Group);

            var project = File.ReadAllText(result.Project);
            project.Should().Contain("Re.Module.Contracts.csproj");
            project.Should().Contain("Re.Abi.csproj");
            project.Should().Contain("Re.Contracts.Commands.csproj");
            project.Should().NotContain("Re.Product.csproj");
            project.Should().Contain("<Compile Remove=\"tests/**/*.cs\" />");
            project.Should().Contain(
                "<None Include=\"sandbox.grants.json\" CopyToOutputDirectory=\"PreserveNewest\" />");
            project.Should().Contain("Re.Module.Analyzers.csproj");
            project.Should().Contain("OutputItemType=\"Analyzer\"");
            project.Should().Contain("ReferenceOutputAssembly=\"false\"");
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
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void DefaultScaffoldUsesConformanceOnly()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = CreateSdkWorkspace(root, includeTesting: false);
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts));

            result.Files.Should().NotContain(path => path.EndsWith("ModuleHostTests.cs", StringComparison.Ordinal));
            File.ReadAllText(result.TestProject).Should().NotContain("Re.Module.Testing");
            File.ReadAllText(result.Project).Should().Contain("Re.Module.Analyzers.csproj");
            File.ReadAllText(Path.Combine(result.Root, "tests", "Acme.Game.Tests", "ModuleTests.cs"))
                .Should().Contain("ModuleConformance.Inspect");
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void InfersTheTestingProjectBesideALocalContractsProject()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = CreateSdkWorkspace(root, includeTesting: true);
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts));

            result.Files.Should().Contain(
                path => path.EndsWith("ModuleHostTests.cs", StringComparison.Ordinal));
            File.ReadAllText(result.TestProject)
                .Should().Contain("Re.Module.Testing.csproj");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateSdkWorkspace(
        string root,
        bool includeTesting,
        bool includeAnalyzers = true)
    {
        var contracts = Path.Combine(root, "sdk", "src", "Re.Module.Contracts");
        Directory.CreateDirectory(contracts);
        File.WriteAllText(Path.Combine(contracts, "Re.Module.Contracts.csproj"), "<Project />");
        if (includeAnalyzers)
        {
            var analyzers = Path.Combine(root, "sdk", "src", "Re.Module.Analyzers");
            Directory.CreateDirectory(analyzers);
            File.WriteAllText(
                Path.Combine(analyzers, "Re.Module.Analyzers.csproj"), "<Project />");
        }
        foreach (var id in new[] { "Re.Abi", "Re.Contracts.Commands" })
        {
            var directory = Path.Combine(root, "rook-core", "src", id);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, id + ".csproj"), "<Project />");
        }
        if (includeTesting)
        {
            var testing = Path.Combine(root, "sdk", "src", "Re.Module.Testing");
            Directory.CreateDirectory(testing);
            File.WriteAllText(Path.Combine(testing, "Re.Module.Testing.csproj"), "<Project />");
        }
        return contracts;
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

            var project = File.ReadAllText(result.Project);
            project.Should().Contain(
                $"<PackageReference Include=\"Re.Module.Contracts\" Version=\"{ModuleTemplate.DefaultContractsVersion}\" />");
            project.Should().Contain(
                $"<PackageReference Include=\"Re.Module.Analyzers\" Version=\"{ModuleTemplate.DefaultContractsVersion}\"");
            project.Should().Contain("PrivateAssets=\"all\"");
            project.Should().Contain("analyzers");
            var manifest = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(result.Root, "module.json"))).RootElement;
            manifest.GetProperty("schemaVersion").GetInt32().Should().Be(5);
            manifest.GetProperty("contributes").GetProperty("games")
                .EnumerateArray().Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }


    [Fact]
    public void CreatesAnExtensionWithoutAGameCard()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Plugin",
                OutputDirectory: root,
                Template: ModuleTemplateKind.Extension));

            var manifest = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(result.Root, "module.json"))).RootElement;
            manifest.GetProperty("kind").GetString().Should().Be("extension");
            manifest.GetProperty("distribution").GetString().Should().Be("registry");
            manifest.GetProperty("contributes").GetProperty("commandRoots")
                .EnumerateArray().Select(root => root.GetString())
                .Should().Equal(result.Group);

            var source = File.ReadAllText(Path.Combine(result.Root, "PluginModule.cs"));
            source.Should().NotContain("IGameStatus");
            source.Should().NotContain("AddGame");
            source.Should().Contain("AddPlugin");

            File.ReadAllText(Path.Combine(result.Root, "tests", "Acme.Plugin.Tests", "ModuleTests.cs"))
                .Should().Contain("ModuleKind.Extension");
            File.ReadAllText(result.Root + "/README.md")
                .Should().Contain("kind: \"extension\"")
                .And.Contain("sandbox.grants.json");
            File.Exists(Path.Combine(result.Root, "sandbox.grants.json")).Should().BeTrue();
            File.Exists(Path.Combine(result.Root, "PluginContract.cs")).Should().BeTrue();
            source.Should().Contain("DefineExtensionPoint")
                .And.Contain("Contribute(")
                .And.Contain("ExtensionContractContribution")
                .And.NotContain("using Re.Host")
                .And.NotContain("using Re.Cli");
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void ExtensionScaffoldCarriesACompilableContractLaneExample()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = CreateSdkWorkspace(root, includeTesting: true);
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Plugin",
                OutputDirectory: root,
                ContractsProject: contracts,
                Template: ModuleTemplateKind.Extension));

            result.Files.Should().Contain(
                path => path.EndsWith("PluginContract.cs", StringComparison.Ordinal));
            var contract = File.ReadAllText(Path.Combine(result.Root, "PluginContract.cs"));
            contract.Should().Contain("ExtensionPointContractDeclaration")
                .And.Contain("ExtensionPointPolicy")
                .And.Contain("WireMode.Serializable")
                .And.Contain("ExtensionOperationReply")
                .And.Contain("ExtensionContractRules.MaxRequestBytes")
                .And.Contain("JsonDocumentOptions")
                .And.NotContain("Re.Host")
                .And.NotContain("Re.Cli");

            var module = File.ReadAllText(Path.Combine(result.Root, "PluginModule.cs"));
            module.Should().Contain("PluginContract.Declaration")
                .And.Contain("PluginContract.Policy")
                .And.Contain("PluginContract.HandleAsync")
                .And.Contain("ExtensionContractContribution")
                .And.Contain("ContributionMeta")
                .And.NotContain("Re.Host");

            var hostTest = File.ReadAllText(
                Path.Combine(result.Root, "tests", "Acme.Plugin.Tests", "ModuleHostTests.cs"));
            hostTest.Should().Contain("IExtensionContractRuntime")
                .And.Contain("Resolve(PluginContract.Id)")
                .And.Contain("TryGetSingle")
                .And.Contain("InvokeAsync");

            File.ReadAllText(Path.Combine(result.Root, "README.md"))
                .Should().Contain("Contract extension point")
                .And.Contain("PluginContract.cs")
                .And.Contain("IExtensionContractRuntime");
            File.ReadAllText(result.Project).Should().NotContain("Re.Host");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExternalSampleContractLaneIsBoundedStrictJson()
    {
        ExtensionContractRules.IsValidPointId(ExternalContract.Id).Should().BeTrue();
        ExtensionContractRules.IsValidName(ExternalContract.Contract.Id).Should().BeTrue();
        ExtensionContractRules.IsValidDigest(ExternalContract.Contract.Digest).Should().BeTrue();
        ExternalContract.Declaration.Contract.Should().Be(ExternalContract.Contract);
        ExternalContract.Declaration.Operations.Should().Equal(ExternalContract.Operations);
        ExternalContract.Operations.Should().NotBeEmpty()
            .And.OnlyContain(operation => ExtensionContractRules.IsValidName(operation));
        ExternalContract.Policy.Wire.Should().Be(WireMode.Serializable);
        ExternalContract.Policy.MinimumTrust.Should().Be(TrustLevel.Unsigned);

        using (var descriptor = JsonDocument.Parse(
            ExternalContract.Descriptor,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            }))
        {
            descriptor.RootElement.ValueKind.Should().Be(JsonValueKind.Object);
            descriptor.RootElement.GetProperty("name").GetString().Should().Be("re.sample.external");
        }

        var echoed = await ExternalContract.HandleAsync(
            ExternalContract.EchoOperation,
            Encoding.UTF8.GetBytes("{\"name\":\"world\"}"),
            CancellationToken.None);
        echoed.Ok.Should().BeTrue(echoed.ErrorMessage ?? string.Empty);
        Encoding.UTF8.GetString(echoed.Value.Span).Should().Be("{\"name\":\"world\"}");

        var malformed = await ExternalContract.HandleAsync(
            ExternalContract.EchoOperation,
            Encoding.UTF8.GetBytes("{bad"),
            CancellationToken.None);
        malformed.Ok.Should().BeFalse();
        malformed.ErrorCode.Should().Be("external.request-invalid");

        var nonObject = await ExternalContract.HandleAsync(
            ExternalContract.EchoOperation,
            Encoding.UTF8.GetBytes("[]"),
            CancellationToken.None);
        nonObject.Ok.Should().BeFalse();
        nonObject.ErrorCode.Should().Be("external.request-invalid");

        var unknown = await ExternalContract.HandleAsync(
            "missing",
            Encoding.UTF8.GetBytes("{}"),
            CancellationToken.None);
        unknown.Ok.Should().BeFalse();
        unknown.ErrorCode.Should().Be("external.operation-unknown");

        var oversized = await ExternalContract.HandleAsync(
            ExternalContract.EchoOperation,
            new byte[ExtensionContractRules.MaxRequestBytes + 1],
            CancellationToken.None);
        oversized.Ok.Should().BeFalse();
        oversized.ErrorCode.Should().Be("external.request-too-large");
    }

    [Fact]
    public void WritesALocalSdkFeedWhenOneIsSupplied()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        var feed = Path.Combine(root, "sdk-feed");
        Directory.CreateDirectory(feed);
        File.WriteAllText(
            Path.Combine(feed, "Re.Module.Contracts.9.9.9.nupkg"),
            "placeholder");
        try
        {
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Plugin",
                OutputDirectory: root,
                ContractsVersion: "9.9.9",
                SdkFeed: feed));

            var config = File.ReadAllText(Path.Combine(result.Root, "nuget.config"));
            config.Should().Contain("rook-sdk");
            config.Should().Contain(feed.Replace("&", "&amp;", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void FindsTheContractsProjectFromANestedSourceCheckout()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = Path.Combine(root, "rook-core", "src", "Re.Module.Contracts");
            Directory.CreateDirectory(contracts);
            File.WriteAllText(
                Path.Combine(contracts, "Re.Module.Contracts.csproj"),
                "<Project />");
            var launch = Path.Combine(root, "rook", "artifacts", "rl-publish");
            Directory.CreateDirectory(launch);

            ModuleTemplate.FindContractsProject(launch).Should().Be(contracts);
            ModuleTemplate.FindContractsProject(Path.Combine(root, "rook-core"))
                .Should().Be(contracts);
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
    public void AnOlderContractsCheckoutWithoutTheAnalyzerProjectOmitsTheReference()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var contracts = CreateSdkWorkspace(root, includeTesting: false, includeAnalyzers: false);
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsProject: contracts));

            File.ReadAllText(result.Project).Should().NotContain("Re.Module.Analyzers");
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void PinsTheAnalyzerPackageToTheContractsVersion()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-module-template-tests", Guid.NewGuid().ToString("n"));
        try
        {
            var result = ModuleTemplate.Create(new ModuleTemplateRequest(
                "Acme.Game",
                OutputDirectory: root,
                ContractsVersion: "9.9.9"));

            var project = File.ReadAllText(result.Project);
            project.Should().Contain(
                "<PackageReference Include=\"Re.Module.Analyzers\" Version=\"9.9.9\"");
            project.Should().Contain("PrivateAssets=\"all\"");
            project.Should().NotContain("Re.Module.Analyzers.csproj");
        }
        finally
        {
            if (Directory.Exists(root))
                TestDirectory.Delete(root);
        }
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
                TestDirectory.Delete(root);
        }
    }
}
