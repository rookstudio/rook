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
        loaded.Modules[0].ContractAssemblyVersion.Should().Be(
            $"{ModuleContract.Version}.0.0.0");
        var origin = loaded.Modules[0].Origin;
        origin.ModuleId.Should().Be("external-sample");
        origin.ManifestVersion.Should().Be("1.0.0");
        origin.SchemaVersion.Should().Be(1);
        origin.GenerationId.Should().Be(loaded.GenerationId);
        origin.SnapshotPath.Should().Be(moduleDirectory);
        origin.Verification.Should().Be(nameof(ModuleVerification.Unsigned));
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


    [Fact]
    public void DeclaredGamesMustMatchAddGameCalls()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var manifestPath = Path.Combine(moduleDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["schemaVersion"] = 3;
        manifest["contributes"] = System.Text.Json.Nodes.JsonNode.Parse(
            "{\"games\":[{\"id\":\"eco:external\",\"name\":\"External\"}]}");
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices());

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("contributes.games does not match", StringComparison.Ordinal)
            && error.Contains("missing AddGame: eco:external", StringComparison.Ordinal));
    }

    [Fact]
    public void OptionalOrderingPlacesPresentModulesBeforeTheDependent()
    {
        var errors = new List<string>();
        var after = Manifest("after", afterOptional: ["before"]);
        var before = Manifest("before");

        var ordered = LauncherModuleLoader.Order([after, before], errors);

        errors.Should().BeEmpty();
        ordered.Select(manifest => manifest.Id).Should().Equal("before", "after");
    }

    [Fact]
    public void AbsentOptionalModuleIsIgnoredInsteadOfSkippingTheDependent()
    {
        var errors = new List<string>();

        var ordered = LauncherModuleLoader.Order(
            [Manifest("only", afterOptional: ["accounts"])],
            errors);

        errors.Should().BeEmpty();
        ordered.Should().ContainSingle(manifest => manifest.Id == "only");
    }

    [Fact]
    public void ConflictingAssemblyBytesRejectTheLaterModule()
    {
        using var tree = new TempTree();
        var first = tree.PathFor("first");
        var second = tree.PathFor("second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllBytes(Path.Combine(first, "same.dll"), [0x01]);
        File.WriteAllBytes(Path.Combine(second, "same.dll"), [0x02]);
        var errors = new List<string>();

        var rejected = LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first), ("second", second)],
            errors);

        rejected.Should().Equal("second");
        errors.Should().ContainSingle().Which
            .Should().Contain("first").And.Contain("second").And.Contain("same.dll");
    }

    [Fact]
    public void IdenticalAssemblyBytesAreSharedWithoutAConflict()
    {
        using var tree = new TempTree();
        var first = tree.PathFor("first");
        var second = tree.PathFor("second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllBytes(Path.Combine(first, "same.dll"), [0x01]);
        File.WriteAllBytes(Path.Combine(second, "same.dll"), [0x01]);
        var errors = new List<string>();

        var rejected = LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first), ("second", second)],
            errors);

        rejected.Should().BeEmpty();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void ModuleOwnedAssemblyBuildDriftWithTheSameIdentityIsShared()
    {
        using var tree = new TempTree();
        var first = tree.PathFor("first");
        var second = tree.PathFor("second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        var source = Path.Combine(AppContext.BaseDirectory, "Re.GameKit.dll");
        File.Copy(source, Path.Combine(first, "Re.GameKit.dll"));
        File.WriteAllBytes(
            Path.Combine(second, "Re.GameKit.dll"),
            [.. File.ReadAllBytes(source), 0]);
        var errors = new List<string>();

        var rejected = LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first), ("second", second)],
            errors);

        rejected.Should().BeEmpty();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void ModuleOwnedAssemblyIdentityChangeRejectsTheLaterModule()
    {
        using var tree = new TempTree();
        var first = tree.PathFor("first");
        var second = tree.PathFor("second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "Re.GameKit.dll"),
            Path.Combine(first, "Re.GameKit.dll"));
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "Re.Module.Contracts.dll"),
            Path.Combine(second, "Re.GameKit.dll"));
        var errors = new List<string>();

        var rejected = LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first), ("second", second)],
            errors);

        rejected.Should().Equal("second");
        errors.Should().ContainSingle().Which
            .Should().Contain("different versions").And.Contain("Re.GameKit.dll");
    }

    [Fact]
    public void AdmissionDependencySkipsOnlyARequiredMissingModule()
    {
        var required = new ModuleManifest
        {
            Id = "dependent",
            Assembly = "dependent.dll",
            Entry = "dependent",
            SchemaVersion = 4,
            Requires = [new ModuleRequirement("core", "*")],
        };
        var optional = required with
        {
            Requires = [new ModuleRequirement("core", "*", Optional: true)],
        };

        LauncherModuleLoader.MissingAdmissionDependency(
                required, new HashSet<string>(), null)!
            .Id.Should().Be("core");
        LauncherModuleLoader.MissingAdmissionDependency(
                required, new HashSet<string> { "core" }, null)
            .Should().BeNull();
        LauncherModuleLoader.MissingAdmissionDependency(
                required, new HashSet<string>(), new HashSet<string> { "core" })
            .Should().BeNull();
        LauncherModuleLoader.MissingAdmissionDependency(
                optional, new HashSet<string>(), null)
            .Should().BeNull();
    }

    [Fact]
    public void RequiredVersionRangeRefusesAnInstalledVersionOutsideIt()
    {
        var errors = new List<string>();

        var ordered = LauncherModuleLoader.Order(
            [
                new ModuleManifest
                {
                    Id = "dependent",
                    Assembly = "dependent.dll",
                    Entry = "dependent",
                    SchemaVersion = 4,
                    Requires = [new ModuleRequirement("core", "^1.0.0")],
                },
                new ModuleManifest
                {
                    Id = "core",
                    Assembly = "core.dll",
                    Entry = "core",
                    SchemaVersion = 1,
                    Version = "2.0.0",
                },
            ],
            errors);

        errors.Should().Contain(error => error.Contains("matching '^1.0.0'", StringComparison.Ordinal)
            && error.Contains("2.0.0", StringComparison.Ordinal));
        ordered.Select(manifest => manifest.Id).Should().Equal("core");
    }

    [Fact]
    public void OptionalRequirementOutsideRangeDoesNotSkipTheDependent()
    {
        var errors = new List<string>();

        var ordered = LauncherModuleLoader.Order(
            [
                new ModuleManifest
                {
                    Id = "dependent",
                    Assembly = "dependent.dll",
                    Entry = "dependent",
                    SchemaVersion = 4,
                    Requires = [new ModuleRequirement("core", "^1.0.0", Optional: true)],
                },
                new ModuleManifest
                {
                    Id = "core",
                    Assembly = "core.dll",
                    Entry = "core",
                    SchemaVersion = 1,
                    Version = "2.0.0",
                },
            ],
            errors);

        errors.Should().BeEmpty();
        ordered.Select(manifest => manifest.Id).Should().Equal("core", "dependent");
    }

    [Fact]
    public void OptionalOrderingCycleIsStillRefused()
    {
        var errors = new List<string>();

        var ordered = LauncherModuleLoader.Order(
            [
                Manifest("first", afterOptional: ["second"]),
                Manifest("second", afterOptional: ["first"]),
            ],
            errors);

        errors.Should().Contain(error => error.Contains("cycle", StringComparison.Ordinal));
        ordered.Should().BeEmpty();
    }

    [Fact]
    public void PersistentSnapshotIsReusedAndSurvivesUnload()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var cacheRoot = tree.PathFor("cache");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }

        var generations = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample"));
        generations.Should().ContainSingle("a first load fills exactly one snapshot generation");
        var firstGeneration = generations.Single();

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
            second.Modules.Should().ContainSingle();
        }

        Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample"))
            .Should().ContainSingle("the unchanged module reuses the existing bytes")
            .Which.Should().Be(firstGeneration);
        Directory.Exists(firstGeneration).Should()
            .BeTrue("a persistent snapshot is not deleted when the generation unloads");

        File.SetLastWriteTimeUtc(
            Path.Combine(moduleDirectory, "module.json"),
            DateTime.UtcNow.AddMinutes(5));
        using (var third = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            third.Errors.Should().BeEmpty(string.Join("; ", third.Errors));
            third.Modules.Should().ContainSingle();
        }

        Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample"))
            .Should().HaveCount(2, "a changed module fills a new generation and keeps the previous one");
    }

    [Fact]
    public void EphemeralSnapshotIsDeletedWhenTheSetUnloads()
    {
        using var tree = new TempTree();
        CopySample(tree.PathFor("modules/external-sample"));
        var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"), new ModuleServices());
        loaded.SnapshotsForTests.Should().ContainSingle();
        var snapshot = loaded.SnapshotsForTests.Single();
        Directory.Exists(snapshot).Should().BeTrue();

        loaded.Dispose();

        Directory.Exists(snapshot).Should().BeFalse(
            "the one-shot composition must dispose its generation instead of leaking /tmp trees");
    }

    private static ModuleManifest Manifest(
        string id,
        string[]? afterOptional = null) => new()
        {
            Id = id,
            Assembly = id + ".dll",
            Entry = id,
            SchemaVersion = 2,
            AfterOptional = afterOptional,
        };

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
