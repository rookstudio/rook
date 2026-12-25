using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
        var paths = new Re.Platform.Local.ProductPaths(tree.PathFor("data"), tree.PathFor("config"),
            tree.PathFor("cache"), tree.PathFor("run"));
        ModuleCatalogProjection.Publish(paths, loaded).Should().BeNull(
            "a command-specific dependency closure must never replace the global catalog");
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

    [Fact]
    public void PersistentSnapshotObjectStoreDeduplicatesFilesAcrossGenerations()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var cacheRoot = tree.PathFor("cache");
        var objectsDirectory = Path.Combine(cacheRoot, ".objects");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }

        var objectFiles = Directory.GetFiles(objectsDirectory);
        objectFiles.Should().NotBeEmpty("every regular snapshot file has a content-addressed object");
        objectFiles.All(path =>
        {
            var name = Path.GetFileName(path);
            return name.Length == 64
                && name.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
        }).Should().BeTrue("object names are lower-case SHA-256 digests");
        var firstGeneration = Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample")).Single();
        File.Exists(firstGeneration + ".objects.json").Should().BeTrue(
            "a ready snapshot keeps its object reference sidecar");
        using (var sidecar = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(firstGeneration + ".objects.json")))
        {
            sidecar.RootElement.GetProperty("version").GetInt32().Should().Be(1);
            sidecar.RootElement.GetProperty("objects").GetArrayLength().Should().Be(objectFiles.Length);
        }

        var firstSnapshotBytes = SnapshotBytes(firstGeneration);
        var objectBytes = objectFiles.Sum(path => new FileInfo(path).Length);
        objectBytes.Should().BeLessThanOrEqualTo(firstSnapshotBytes);
        foreach (var file in Directory.EnumerateFiles(
                     firstGeneration, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(firstGeneration, file);
            File.ReadAllBytes(file).Should().Equal(
                File.ReadAllBytes(Path.Combine(moduleDirectory, relative)));
        }

        var objectsBefore = objectFiles.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        File.SetLastWriteTimeUtc(
            Path.Combine(moduleDirectory, "module.json"),
            DateTime.UtcNow.AddMinutes(5));
        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
            second.Modules.Should().ContainSingle();
        }

        var generations = Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample"));
        generations.Should().HaveCount(2, "a changed fingerprint keeps the previous generation");
        Directory.GetFiles(objectsDirectory).Select(Path.GetFileName)
            .Should().BeEquivalentTo(
                objectsBefore,
                "an unchanged file in a new generation reuses its object instead of writing a duplicate");
        var totalSnapshotBytes = SnapshotBytes(Path.Combine(cacheRoot, "external-sample"));
        (objectBytes * 2).Should().BeLessOrEqualTo(
            totalSnapshotBytes,
            "two generations store the same payload bytes while the object store keeps one copy");
    }

    [Fact]
    public void PersistentSnapshotObjectStoreSharesDuplicatesAcrossModules()
    {
        using var tree = new TempTree();
        var modulesRoot = tree.PathFor("modules");
        var firstDirectory = Path.Combine(modulesRoot, "a-external");
        CopySample(firstDirectory);
        var secondDirectory = Path.Combine(modulesRoot, "b-conflict");
        CopySample(secondDirectory);
        var manifestPath = Path.Combine(secondDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(manifestPath))!.AsObject();
        manifest["id"] = "external-conflict";
        manifest["entry"] = "Re.Sample.ExternalModule.ConflictingPluginModule";
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var cacheRoot = tree.PathFor("cache");

        using var loaded = LauncherModuleLoader.Load(
            modulesRoot, new ModuleServices(), snapshotCacheRoot: cacheRoot);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().HaveCount(2);
        var generations = new[] { "external-sample", "external-conflict" }
            .Select(id => Directory.GetDirectories(Path.Combine(cacheRoot, id)).Single())
            .ToArray();
        var assemblyDigest = Sha256Hex(File.ReadAllBytes(
            Path.Combine(firstDirectory, "Re.Sample.ExternalModule.dll")));
        File.Exists(Path.Combine(cacheRoot, ".objects", assemblyDigest)).Should().BeTrue(
            "the duplicate engine assembly is stored once under its content digest");
        foreach (var generation in generations)
        {
            File.ReadAllText(generation + ".objects.json").Should().Contain(assemblyDigest);
            File.ReadAllBytes(Path.Combine(generation, "Re.Sample.ExternalModule.dll"))
                .Should().Equal(File.ReadAllBytes(
                    Path.Combine(firstDirectory, "Re.Sample.ExternalModule.dll")));
        }
        var firstFileCount = Directory.GetFiles(
            generations[0], "*", SearchOption.AllDirectories).Length;
        Directory.GetFiles(Path.Combine(cacheRoot, ".objects")).Length
            .Should().BeLessThan(
                firstFileCount * 2,
                "duplicate files across two modules point at one shared object");
    }

    [Fact]
    public void PersistentSnapshotObjectStorePreservesExecutableMode()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var executable = Path.Combine(moduleDirectory, "net", "rook-net");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "#!/bin/sh\necho rook\n");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(executable, mode);
        var cacheRoot = tree.PathFor("cache");

        using var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        var generation = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        File.GetUnixFileMode(Path.Combine(generation, "net", "rook-net")).Should().Be(mode);
        var digest = Sha256Hex(File.ReadAllBytes(executable));
        File.GetUnixFileMode(Path.Combine(cacheRoot, ".objects", digest)).Should().Be(mode);
    }

    [Fact]
    public void SnapshotObjectIsAnImmutableCopyNotASourceHardlink()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var payload = Path.Combine(moduleDirectory, "payload.txt");
        File.WriteAllText(payload, "source-bytes");
        var cacheRoot = tree.PathFor("cache");

        using (var loaded = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        }

        var generation = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        var digest = Sha256Hex("source-bytes");
        var objectPath = Path.Combine(cacheRoot, ".objects", digest);
        File.Exists(objectPath).Should().BeTrue();
        File.WriteAllText(payload, "rebuilt-source");

        File.ReadAllText(objectPath).Should().Be("source-bytes",
            "a rebuilt source directory must not mutate a cached object");
        File.ReadAllText(Path.Combine(generation, "payload.txt")).Should().Be("source-bytes");
    }

    [Fact]
    public void WarmPersistentSnapshotHitDoesNotRewriteObjectsOrSidecar()
    {
        using var tree = new TempTree();
        CopySample(tree.PathFor("modules/external-sample"));
        var cacheRoot = tree.PathFor("cache");
        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
        }

        var generation = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        var sidecar = generation + ".objects.json";
        var objects = Directory.GetFiles(Path.Combine(cacheRoot, ".objects"));
        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var sidecarBytes = File.ReadAllBytes(sidecar);
        File.SetLastWriteTimeUtc(sidecar, stamp);
        foreach (var obj in objects)
            File.SetLastWriteTimeUtc(obj, stamp);

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
            second.Modules.Should().ContainSingle();
        }

        File.GetLastWriteTimeUtc(sidecar).Should().Be(stamp);
        File.ReadAllBytes(sidecar).Should().Equal(sidecarBytes);
        foreach (var obj in objects)
            File.GetLastWriteTimeUtc(obj).Should().Be(stamp);
        Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample"))
            .Should().ContainSingle();
    }

    [Fact]
    public void WarmPersistentSnapshotHitUsesFingerprintCacheAndRepairsCorruptCache()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var cacheRoot = tree.PathFor("cache");
        var moduleRoot = Path.Combine(cacheRoot, "external-sample");
        var cachePath = Path.Combine(moduleRoot, ".fingerprints.json");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }

        File.Exists(cachePath).Should().BeTrue(
            "a filled snapshot persists its metadata-signature to fingerprint mapping");
        string metadataSignature;
        string fingerprint;
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            var root = document.RootElement;
            root.GetProperty("version").GetInt32().Should().Be(1);
            metadataSignature = root.GetProperty("metadataSignature").GetString()!;
            fingerprint = root.GetProperty("fingerprint").GetString()!;
        }
        metadataSignature.Should().MatchRegex("^[0-9a-f]{64}$");
        fingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        fingerprint.Should().Be(LauncherModuleLoader.ModuleFingerprint(
            moduleDirectory, new List<string>()));
        var generation = Directory.GetDirectories(moduleRoot).Single();

        var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var cachedBytes = File.ReadAllBytes(cachePath);
        File.SetLastWriteTimeUtc(cachePath, stamp);
        using (var warm = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            warm.Errors.Should().BeEmpty(string.Join("; ", warm.Errors));
            warm.Modules.Should().ContainSingle();
        }
        File.GetLastWriteTimeUtc(cachePath).Should().Be(stamp,
            "a warm hit reuses the cached fingerprint without recomputing or rewriting the sidecar");
        File.ReadAllBytes(cachePath).Should().Equal(cachedBytes);
        Directory.GetDirectories(moduleRoot).Should().ContainSingle().Which.Should().Be(generation);

        File.WriteAllText(cachePath, "{ not json");
        using (var repaired = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            repaired.Errors.Should().BeEmpty(string.Join("; ", repaired.Errors));
            repaired.Modules.Should().ContainSingle();
        }
        File.GetLastWriteTimeUtc(cachePath).Should().BeAfter(stamp);
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            var root = document.RootElement;
            root.GetProperty("version").GetInt32().Should().Be(1);
            root.GetProperty("metadataSignature").GetString().Should().Be(metadataSignature);
            root.GetProperty("fingerprint").GetString().Should().Be(fingerprint);
        }

        var staleFingerprint = new string('a', 64);
        if (staleFingerprint == fingerprint)
            staleFingerprint = new string('b', 64);
        var staleCache = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(cachePath))!.AsObject();
        staleCache["fingerprint"] = staleFingerprint;
        File.WriteAllText(cachePath, staleCache.ToJsonString());
        using (var stale = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            stale.Errors.Should().BeEmpty(string.Join("; ", stale.Errors));
            stale.Modules.Should().ContainSingle();
        }
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            document.RootElement.GetProperty("fingerprint").GetString().Should().Be(fingerprint,
                "a cache entry whose snapshot generation is not ready is recomputed and repaired");
        }
        Directory.GetDirectories(moduleRoot).Should().ContainSingle(
            "corrupt and stale cache entries fall back to the exact fingerprint");
    }

    [Fact]
    public void SameSizeSameMtimeContentRewriteInvalidatesCachedFingerprint()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var payload = Path.Combine(moduleDirectory, "payload.txt");
        File.WriteAllText(payload, "aaaa");
        var payloadStamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(payload, payloadStamp);
        var cacheRoot = tree.PathFor("cache");
        var moduleRoot = Path.Combine(cacheRoot, "external-sample");
        var cachePath = Path.Combine(moduleRoot, ".fingerprints.json");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }
        if (!OperatingSystem.IsLinux())
        {
            File.WriteAllText(payload, "bbbb");
            File.SetLastWriteTimeUtc(payload, payloadStamp);
            using var exactFallback = LauncherModuleLoader.Load(
                tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot);
            exactFallback.Errors.Should().BeEmpty(string.Join("; ", exactFallback.Errors));
            Directory.GetDirectories(moduleRoot).Should().HaveCount(2,
                "platforms without cached ctime fall back to hashing the exact contents");
            return;
        }

        string firstFingerprint;
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            firstFingerprint = document.RootElement.GetProperty("fingerprint").GetString()!;
        }
        // Coarse filesystem timestamps can share a tick with the initial write, so advance
        // before rewriting to ensure ctime strictly moves while size and mtime stay fixed.
        Thread.Sleep(50);
        File.WriteAllText(payload, "bbbb");
        File.SetLastWriteTimeUtc(payload, payloadStamp);
        File.GetLastWriteTimeUtc(payload).Should().Be(payloadStamp);
        new FileInfo(payload).Length.Should().Be(4);

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
            second.Modules.Should().ContainSingle();
        }
        Directory.GetDirectories(moduleRoot).Should().HaveCount(2,
            "ctime/inode metadata catches content changes that preserve size and mtime");
        string secondFingerprint;
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            secondFingerprint = document.RootElement.GetProperty("fingerprint").GetString()!;
        }
        secondFingerprint.Should().NotBe(firstFingerprint);
        secondFingerprint.Should().Be(LauncherModuleLoader.ModuleFingerprint(
            moduleDirectory, new List<string>()));
    }

    [Fact]
    public void FingerprintCacheStillVerifiesSnapshotTrust()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var manifestPath = Path.Combine(moduleDirectory, "module.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(manifestPath))!.AsObject();
        var assemblyName = manifest["assembly"]!.GetValue<string>();
        manifest["sha256"] = ModuleTrustVerifier.ComputeSha256(
            Path.Combine(moduleDirectory, assemblyName));
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var cacheRoot = tree.PathFor("cache");
        var moduleRoot = Path.Combine(cacheRoot, "external-sample");
        var cachePath = Path.Combine(moduleRoot, ".fingerprints.json");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
            first.Modules.Should().ContainSingle();
        }

        var firstGeneration = Directory.GetDirectories(moduleRoot).Single();
        string cachedFingerprint;
        using (var document = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText(cachePath)))
        {
            cachedFingerprint = document.RootElement.GetProperty("fingerprint").GetString()!;
        }
        var tamperedFingerprint = new string('c', 64);
        if (tamperedFingerprint == cachedFingerprint)
            tamperedFingerprint = new string('d', 64);
        var tamperedGeneration = Path.Combine(moduleRoot, tamperedFingerprint);
        CopyDirectory(firstGeneration, tamperedGeneration);
        var tamperedAssembly = Path.Combine(tamperedGeneration, assemblyName);
        WaitForWritable(tamperedAssembly);
        var bytes = File.ReadAllBytes(tamperedAssembly);
        bytes[0] ^= 0xff;
        File.WriteAllBytes(tamperedAssembly, bytes);
        File.WriteAllText(tamperedGeneration + ".ready", tamperedFingerprint);

        var cacheNode = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(cachePath))!.AsObject();
        cacheNode["fingerprint"] = tamperedFingerprint;
        File.WriteAllText(cachePath, cacheNode.ToJsonString());

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Modules.Should().BeEmpty(
                "the cached fingerprint selects a ready generation but never skips snapshot trust");
            second.Errors.Should().Contain(error =>
                error.Contains("digest mismatch", StringComparison.Ordinal));
        }
        Directory.Exists(firstGeneration).Should().BeTrue();
    }

    [Fact]
    public void PruneRemovesOldGenerationObjectsAndSidecars()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var payload = Path.Combine(moduleDirectory, "payload.txt");
        File.WriteAllText(payload, "generation-one");
        var cacheRoot = tree.PathFor("cache");

        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
        }
        var generationOne = Directory.GetDirectories(
            Path.Combine(cacheRoot, "external-sample")).Single();
        File.SetLastWriteTimeUtc(generationOne, DateTime.UtcNow.AddHours(-3));
        var objectOne = Path.Combine(cacheRoot, ".objects", Sha256Hex("generation-one"));
        File.Exists(objectOne).Should().BeTrue();
        File.SetLastWriteTimeUtc(objectOne, DateTime.UtcNow.AddHours(-2));

        File.WriteAllText(payload, "generation-two");
        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
        }
        var generationTwo = Directory.GetDirectories(
                Path.Combine(cacheRoot, "external-sample"))
            .Single(path => !string.Equals(path, generationOne, StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(generationTwo, DateTime.UtcNow.AddHours(-2));
        var objectTwo = Path.Combine(cacheRoot, ".objects", Sha256Hex("generation-two"));
        File.Exists(objectTwo).Should().BeTrue();
        File.SetLastWriteTimeUtc(objectTwo, DateTime.UtcNow.AddHours(-2));
        File.Exists(objectOne).Should().BeTrue("generation-one is still the kept previous snapshot");

        File.WriteAllText(payload, "generation-three");
        using (var third = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            third.Errors.Should().BeEmpty(string.Join("; ", third.Errors));
        }

        Directory.Exists(generationOne).Should().BeFalse();
        Directory.Exists(generationTwo).Should().BeTrue();
        Directory.GetDirectories(Path.Combine(cacheRoot, "external-sample")).Should().HaveCount(2);
        File.Exists(generationOne + ".objects.json").Should().BeFalse();
        File.Exists(generationTwo + ".objects.json").Should().BeTrue();
        File.Exists(objectOne).Should().BeFalse(
            "the pruned generation's unreferenced object is collected");
        File.Exists(objectTwo).Should().BeTrue(
            "the kept previous generation still references its object");
        File.Exists(Path.Combine(cacheRoot, ".objects", Sha256Hex("generation-three")))
            .Should().BeTrue();
    }

    [Fact]
    public void OrphanModuleCacheDirectoriesAndObjectsArePruned()
    {
        using var tree = new TempTree();
        CopySample(tree.PathFor("modules/external-sample"));
        var cacheRoot = tree.PathFor("cache");
        using (var first = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            first.Errors.Should().BeEmpty(string.Join("; ", first.Errors));
        }

        var orphanModuleRoot = Path.Combine(cacheRoot, "removed-module");
        var orphanGeneration = Path.Combine(orphanModuleRoot, "generation");
        Directory.CreateDirectory(orphanGeneration);
        File.WriteAllText(orphanGeneration + ".ready", "generation");
        var orphanDigest = Sha256Hex("orphan-payload");
        var orphanObject = Path.Combine(cacheRoot, ".objects", orphanDigest);
        File.WriteAllText(orphanObject, "orphan-payload");
        File.SetLastWriteTimeUtc(orphanObject, DateTime.UtcNow.AddHours(-2));
        File.WriteAllText(
            orphanGeneration + ".objects.json",
            $"{{\"version\":1,\"objects\":[\"{orphanDigest}\"]}}");
        var hidden = Path.Combine(cacheRoot, ".hidden-keep");
        Directory.CreateDirectory(hidden);
        File.WriteAllText(Path.Combine(hidden, "keep.txt"), "keep");

        using (var second = LauncherModuleLoader.Load(
                   tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot))
        {
            second.Errors.Should().BeEmpty(string.Join("; ", second.Errors));
            second.Modules.Should().ContainSingle();
        }

        Directory.Exists(cacheRoot).Should().BeTrue("the configured cache root is never deleted");
        Directory.Exists(orphanModuleRoot).Should().BeFalse();
        Directory.Exists(orphanGeneration).Should().BeFalse();
        File.Exists(orphanObject).Should().BeFalse();
        Directory.Exists(Path.Combine(cacheRoot, "external-sample")).Should().BeTrue(
            "a module still present in a supplied root keeps its cache");
        Directory.Exists(hidden).Should().BeTrue("hidden cache directories are skipped");
        Directory.Exists(Path.Combine(cacheRoot, ".objects")).Should().BeTrue();
    }

    [Fact]
    public void PersistentSnapshotRefusesSymbolicLinkInModuleTree()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        File.CreateSymbolicLink(Path.Combine(moduleDirectory, "linked.bin"), "module.json");
        var cacheRoot = tree.PathFor("cache");

        using var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error => error.Contains("symbolic link", StringComparison.Ordinal));
        Directory.Exists(Path.Combine(cacheRoot, "external-sample")).Should().BeFalse();
        Directory.Exists(Path.Combine(cacheRoot, ".objects")).Should().BeFalse();
    }

    [Fact]
    public void PersistentSnapshotRefusesFifoInModuleTreeWithoutBlocking()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySample(moduleDirectory);
        var fifo = Path.Combine(moduleDirectory, "pipe.bin");
        try
        {
            MkFifo(fifo, 0x180).Should().Be(0, "the harness needs a real FIFO");
            var cacheRoot = tree.PathFor("cache");

            using var loaded = LauncherModuleLoader.Load(
                tree.PathFor("modules"), new ModuleServices(), snapshotCacheRoot: cacheRoot);

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("not a regular file", StringComparison.Ordinal));
            Directory.Exists(Path.Combine(cacheRoot, "external-sample")).Should().BeFalse();
            Directory.Exists(Path.Combine(cacheRoot, ".objects")).Should().BeFalse();
        }
        finally
        {
            try { File.Delete(fifo); } catch (IOException) { }
        }
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Sha256Hex(byte[] value) =>
        Convert.ToHexStringLower(SHA256.HashData(value));

    private static long SnapshotBytes(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);

    [DllImport("libc", SetLastError = true, EntryPoint = "mkfifo")]
    private static extern int MkFifo(string path, int mode);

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

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(
                     source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(
                destination, Path.GetRelativePath(source, directory)));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(
                file,
                Path.Combine(destination, Path.GetRelativePath(source, file)),
                overwrite: false);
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
