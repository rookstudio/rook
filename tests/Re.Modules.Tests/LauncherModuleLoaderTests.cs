using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;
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
        var moduleDirectory = Path.Combine(tree.PathFor("modules"), "external-sample");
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
        origin.SchemaVersion.Should().Be(5);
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
            error.Contains("declares kind 'game' without contributes.games", StringComparison.Ordinal));
    }


    [Fact]
    public void DeclaredGamesMustMatchAddGameCalls()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var manifestPath = Path.Combine(moduleDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["schemaVersion"] = 5;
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
    public void DuplicateDeclaredGameIdsRefuseEveryClaimingModule()
    {
        using var tree = new TempTree();
        WriteFixtureModule(
            tree.PathFor("modules/first"),
            "duplicate-game-first",
            typeof(DuplicateGameClaimFirstModule),
            "eco:duplicate");
        WriteFixtureModule(
            tree.PathFor("modules/second"),
            "duplicate-game-second",
            typeof(DuplicateGameClaimSecondModule),
            "eco:duplicate");

        using var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"), new ModuleServices());

        loaded.Modules.Should().BeEmpty();
        loaded.Games.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("eco:duplicate", StringComparison.Ordinal)
            && error.Contains("duplicate-game-first", StringComparison.Ordinal)
            && error.Contains("duplicate-game-second", StringComparison.Ordinal));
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

    [Fact]
    public void WarmSnapshotHitLeavesIdentityCacheUntouchedAndCorruptCacheRebuilds()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var cacheRoot = tree.PathFor("cache");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
        }

        var generation = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        var identityPath = generation + ".identities.json";
        File.Exists(identityPath).Should().BeTrue(
            "a module with non-shared assemblies writes its identity sidecar once");
        var original = File.ReadAllBytes(identityPath);
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(identityPath, stamp);

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
        }

        File.GetLastWriteTimeUtc(identityPath).Should().Be(stamp,
            "a warm snapshot hit with equivalent cached identities must not rewrite the sidecar");
        File.ReadAllBytes(identityPath).Should().Equal(original);

        File.WriteAllText(identityPath, "{ not json");
        using (var third = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            third.Errors.Should().BeEmpty(string.Join("; ", third.Errors));
        }
        File.GetLastWriteTimeUtc(identityPath).Should().BeAfter(stamp);
        File.ReadAllText(identityPath).Should().Contain("\"version\":1");

        File.Delete(identityPath);
        using (var fourth = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            fourth.Errors.Should().BeEmpty(string.Join("; ", fourth.Errors));
        }
        File.Exists(identityPath).Should().BeTrue("a missing sidecar is rebuilt from the snapshot");
    }

    [Fact]
    public void ConflictingAssemblyAdmissionHonorsCachedIdentitiesAndSkipsRewrite()
    {
        using var tree = new TempTree();
        var first = tree.PathFor("first");
        var second = tree.PathFor("second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllBytes(Path.Combine(first, "same.dll"), [0x01]);
        File.WriteAllBytes(Path.Combine(second, "same.dll"), [0x02]);
        var cached = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            [first] = new Dictionary<string, string>(StringComparer.Ordinal) { ["same.dll"] = "one" },
            [second] = new Dictionary<string, string>(StringComparer.Ordinal) { ["same.dll"] = "two" },
        };
        var errors = new List<string>();
        var stores = 0;

        var rejected = LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first), ("second", second)],
            errors,
            cached,
            (_, _) => stores++);

        rejected.Should().Equal("second");
        errors.Should().ContainSingle().Which
            .Should().Contain("first").And.Contain("second").And.Contain("same.dll");
        stores.Should().Be(0, "the cached maps already equal the complete current maps");

        var written = new List<IReadOnlyDictionary<string, string>>();
        var freshErrors = new List<string>();
        LauncherModuleLoader.ConflictingAssemblyModules(
            [("first", first)],
            freshErrors,
            cachedIdentities: null,
            (_, identities) => written.Add(identities));
        freshErrors.Should().BeEmpty();
        written.Should().ContainSingle();
        written[0].Should().ContainKey("same.dll");
    }

    [Fact]
    public void TamperedPersistentSnapshotIsRefusedEvenOnCacheHit()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var manifestPath = Path.Combine(moduleDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        var assemblyName = manifest["assembly"]!.GetValue<string>();
        manifest["sha256"] = ModuleTrustVerifier.ComputeSha256(
            Path.Combine(moduleDirectory, assemblyName));
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var cacheRoot = tree.PathFor("cache");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }

        var generation = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        var snapshotAssembly = Path.Combine(generation, assemblyName);
        WaitForWritable(snapshotAssembly);
        var bytes = File.ReadAllBytes(snapshotAssembly);
        bytes[0] ^= 0xff;
        File.WriteAllBytes(snapshotAssembly, bytes);

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Modules.Should().BeEmpty(
                "a cache hit still verifies the snapshot bytes, even though source checks are skipped");
            second.Errors.Should().Contain(error =>
                error.Contains("digest mismatch", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void LazyDeclaredRootDoesNotWarnAboutInactiveModules()
    {
        using var tree = new TempTree();
        var active = tree.PathFor("modules/a-active");
        CopySample(active);
        var activeManifestPath = Path.Combine(active, "module.json");
        var activeManifest = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(activeManifestPath))!.AsObject();
        activeManifest["schemaVersion"] = 5;
        activeManifest["contributes"] = System.Text.Json.Nodes.JsonNode.Parse(
            "{\"commandRoots\":[\"external\"]}");
        File.WriteAllText(activeManifestPath, activeManifest.ToJsonString());

        var inactive = tree.PathFor("modules/b-inactive");
        Directory.CreateDirectory(inactive);
        File.WriteAllText(
            Path.Combine(inactive, "module.json"),
            """{"schemaVersion":5,"packageFormat":2,"id":"inactive","assembly":"missing.dll","entry":"Missing","minHostApi":5}""");
        File.WriteAllBytes(Path.Combine(inactive, "Re.UnknownInactive.dll"), [0x4d, 0x5a]);

        using var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"),
            new ModuleServices(),
            activeCommandRoot: "external");

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.Id.Should().Be("external-sample");
        loaded.Warnings.Should().NotContain(warning =>
            warning.Contains("Re.UnknownInactive", StringComparison.Ordinal),
            "inactive modules are filtered before the unclassified-assembly scan");
    }

    [Fact]
    public void ModuleFingerprintIsStableAndSensitiveToMetadata()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("fingerprint");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "module.json"), "{}");
        var data = Path.Combine(directory, "data.txt");
        File.WriteAllBytes(data, [1, 2, 3]);

        var errors = new List<string>();
        var baseline = LauncherModuleLoader.ModuleFingerprint(directory, errors);
        baseline.Should().NotBeNull();
        errors.Should().BeEmpty();
        LauncherModuleLoader.ModuleFingerprint(directory, new List<string>()).Should().Be(baseline);

        File.SetLastWriteTimeUtc(data, File.GetLastWriteTimeUtc(data).AddSeconds(2));
        var mtimeChanged = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
        mtimeChanged.Should().NotBe(baseline);

        File.WriteAllBytes(data, [1, 2, 3, 4]);
        var contentChanged = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
        contentChanged.Should().NotBe(mtimeChanged);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var modeA = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
            File.SetUnixFileMode(
                data,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var modeB = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
            modeB.Should().NotBe(modeA);

            var link = Path.Combine(directory, "link.txt");
            File.CreateSymbolicLink(link, "target-a.txt");
            var linkErrors = new List<string>();
            LauncherModuleLoader.ModuleFingerprint(directory, linkErrors).Should().BeNull(
                "a symbolic link inside a module tree cannot be fingerprinted");
            linkErrors.Should().NotBeEmpty();
            File.Delete(link);

            var contentA = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
            var sameStamp = File.GetLastWriteTimeUtc(data);
            File.WriteAllBytes(data, [1, 2, 3, 5]);
            File.SetLastWriteTimeUtc(data, sameStamp);
            var contentB = LauncherModuleLoader.ModuleFingerprint(directory, new List<string>());
            contentB.Should().NotBe(contentA, "file contents are part of the fingerprint");

            var outside = tree.PathFor("outside");
            Directory.CreateDirectory(outside);
            Directory.CreateSymbolicLink(Path.Combine(directory, "linked-dir"), outside);
            var refusedErrors = new List<string>();
            LauncherModuleLoader.ModuleFingerprint(directory, refusedErrors).Should().BeNull(
                "a symlinked directory cannot be fingerprinted");
            refusedErrors.Should().NotBeEmpty();
        }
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

    private static void WriteFixtureModule(
        string directory,
        string moduleId,
        Type moduleType,
        string declaredGameId)
    {
        Directory.CreateDirectory(directory);
        var assembly = moduleType.Assembly;
        File.Copy(
            assembly.Location,
            Path.Combine(directory, Path.GetFileName(assembly.Location)),
            overwrite: true);
        var deps = Path.ChangeExtension(assembly.Location, ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            new System.Text.Json.Nodes.JsonObject
            {
                ["schemaVersion"] = 5,
                ["id"] = moduleId,
                ["assembly"] = Path.GetFileName(assembly.Location),
                ["minHostApi"] = 5,
                ["entry"] = moduleType.FullName,
                ["contributes"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["games"] = new System.Text.Json.Nodes.JsonArray(
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["id"] = declaredGameId,
                            ["name"] = "Duplicate Claim Game",
                        }),
                },
            }.ToJsonString());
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WaitForWritable(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var probe = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                return;
            }
            catch (Exception exception) when (attempt < 100
                && exception is IOException or UnauthorizedAccessException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(25);
            }
        }
    }
}

public sealed class DuplicateGameClaimFirstModule : ILauncherModule
{
    public string Id => "duplicate-game-first";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder) =>
        builder.AddGame(new DuplicateGameClaimStatus("eco:duplicate"));
}

public sealed class DuplicateGameClaimSecondModule : ILauncherModule
{
    public string Id => "duplicate-game-second";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder) =>
        builder.AddGame(new DuplicateGameClaimStatus("eco:duplicate"));
}

internal sealed class DuplicateGameClaimStatus(string id) : IGameStatus
{
    public string Id => id;

    public string DisplayName => id;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(id, id, false, string.Empty, []));
}
