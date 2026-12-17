using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Modules.Tests;

public sealed class ModuleCatalogFoundationTests : IDisposable
{
    private const string SampleId = "external-sample";
    private readonly string _root = Directory.CreateTempSubdirectory("rook-catalog-").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void DescriptorCanonicalBytesBindDeclarationsAndRoundTrip()
    {
        var first = new ModuleManifest
        {
            Id = SampleId,
            Version = "1.2.3",
            Entry = "Acme.Entry",
            Assembly = "Acme.dll",
            MinHostApi = 4,
            Capabilities = ["z:cap", "a:cap"],
            Settings = ["RL_Z", "RL_A"],
            Permissions = ["files"],
            Platforms = ["linux", "windows"],
            Requires = [new ModuleRequirement("base", ">=1.0.0", true)],
            Contributes = new ModuleContributions(
                [
                    new ModuleGameContribution(
                        "eco:z",
                        "Zed",
                        new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
                        Roots: ["z-root"],
                        Tools: ["tool"]),
                    new ModuleGameContribution("eco:a", "A"),
                ],
                ["library", "game"]),
        };
        var descriptor = ModuleDescriptor.FromManifest(first);
        var bytes = descriptor.CanonicalBytes();
        var digest = descriptor.Digest;

        descriptor.CanonicalBytes().Should().Equal(bytes);
        descriptor.Digest.Should().Be(digest);
        Encoding.UTF8.GetString(bytes).Should().StartWith("{\"schemaVersion\":1,\"id\":\"external-sample\"");
        Encoding.UTF8.GetString(bytes).Should().Contain("\"capabilities\":[\"a:cap\",\"z:cap\"]");
        Encoding.UTF8.GetString(bytes).Should().Contain("\"commandRoots\":[\"game\",\"library\"]");

        var reordered = first with
        {
            Capabilities = ["a:cap", "z:cap"],
            Settings = ["RL_A", "RL_Z"],
            Platforms = ["windows", "linux"],
            Contributes = new ModuleContributions(
                [
                    new ModuleGameContribution("eco:a", "A"),
                    new ModuleGameContribution(
                        "eco:z",
                        "Zed",
                        new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" },
                        Roots: ["z-root"],
                        Tools: ["tool"]),
                ],
                ["game", "library"]),
        };
        ModuleDescriptor.FromManifest(reordered).CanonicalBytes().Should().Equal(bytes,
            "semantic duplicates of the declaration must normalize to one canonical document");

        var changed = first with { Capabilities = ["a:cap", "z:cap", "new:cap"] };
        ModuleDescriptor.FromManifest(changed).Digest.Should().NotBe(digest);

        using var document = JsonDocument.Parse(bytes);
        ModuleDescriptor.TryRead(document.RootElement, out var parsed, out var error).Should().BeTrue(error);
        parsed!.CanonicalBytes().Should().Equal(bytes, "the codec must preserve a canonical descriptor");
        parsed.Digest.Should().Be(digest);
    }

    [Fact]
    public void InspectorRejectsMissingEntryWithoutLoadingAssembly()
    {
        var module = CreateModule(Path.Combine(_root, "missing-entry"), manifest =>
            manifest["entry"] = "Re.Sample.ExternalModule.MissingModule");

        var inspection = ModulePackageInspector.InspectDirectory(module);

        inspection.Valid.Should().BeFalse();
        inspection.Error.Should().Contain("was not found");
        inspection.Verification.Valid.Should().BeTrue("trust checks run before metadata admission");
        inspection.EntryAbi!.Admitted.Should().BeTrue();
        inspection.Tree.Should().NotBeNull();
    }

    [Fact]
    public void InspectorAcceptsTheValidSampleAndSealsItsTree()
    {
        var module = CreateModule(Path.Combine(_root, "valid"));

        var inspection = ModulePackageInspector.InspectDirectory(module);

        inspection.Valid.Should().BeTrue(inspection.Error);
        inspection.Descriptor.Should().NotBeNull();
        inspection.Tree!.Files.Select(file => file.Path).Should().Contain(["module.json", "Re.Sample.ExternalModule.dll"]);
        inspection.Tree.Digest.Should().MatchRegex("^[0-9a-f]{64}$");
        inspection.DescriptorDigest.Should().MatchRegex("^[0-9a-f]{64}$");
        inspection.CanonicalDescriptorDigest.Should().MatchRegex("^[0-9a-f]{64}$");
        inspection.Dependencies.Should().BeEmpty();
    }

    [Fact]
    public void InspectorRejectsASymlinkInsideTheModuleTree()
    {
        var module = CreateModule(Path.Combine(_root, "linked"));
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        try
        {
            File.CreateSymbolicLink(Path.Combine(module, "linked.txt"), Path.Combine(outside, "target.txt"));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return;
        }

        var inspection = ModulePackageInspector.InspectDirectory(module);

        inspection.Valid.Should().BeFalse();
        inspection.Error.Should().Contain("symbolic link");
    }

    [Fact]
    public void ReleaseInventoryRequiresExactDescriptorAndFileTreeMatches()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        var module = CreateModule(Path.Combine(modules, SampleId));
        var inventory = ModuleReleaseInventory.Generate(modules, "release-test", "linux-x64");
        inventory.SchemaVersion.Should().Be(ModuleReleaseInventory.CurrentSchemaVersion);
        inventory.PolicyVersion.Should().Be(ModuleReleaseInventory.CurrentPolicyVersion);
        var entry = inventory.Entries.Should().ContainSingle().Subject;
        entry.Id.Should().Be(SampleId);
        entry.Role.Should().Be(ModuleReleaseInventoryEntry.HostRole);
        entry.Runner.Should().Be(ModuleReleaseInventoryEntry.ManagedRunner);
        entry.PolicyVersion.Should().Be(ModuleReleaseInventory.CurrentPolicyVersion);
        entry.DescriptorDigest.Should().MatchRegex("^[0-9a-f]{64}$");
        entry.TreeDigest.Should().MatchRegex("^[0-9a-f]{64}$");
        entry.Files.Should().Be(2);
        entry.Bytes.Should().BeGreaterThan(0);
        entry.Dependencies.Should().BeEmpty();

        var path = Path.Combine(_root, "release-inventory.json");
        inventory.Write(path);

        ModuleReleaseInventory.TryRead(path, out var read, out var error).Should().BeTrue(error);
        read.Digest.Should().Be(inventory.Digest);
        ModuleReleaseAuthority.TryLoad(path, modules, out var authority, out var loadError)
            .Should().BeTrue(loadError);
        var member = authority!.CheckDirectory(module);
        member.IsReleaseMember.Should().BeTrue(member.Error);
        member.Status.Should().Be(ReleaseInventoryStatus.ReleaseMember);
        member.Reason.Should().Be(ReleaseInventoryReason.ExactMatch);

        var manifestPath = Path.Combine(module, "module.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["version"] = "2.0.0";
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var versionMismatch = authority.CheckDirectory(module);
        versionMismatch.Status.Should().Be(ReleaseInventoryStatus.Mismatch,
            "a changed declaration is no longer the exact release entry");
        versionMismatch.Reason.Should().Be(ReleaseInventoryReason.VersionMismatch);

        manifest["version"] = "1.0.0";
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        File.AppendAllText(Path.Combine(module, "Re.Sample.ExternalModule.dll"), "tampered");
        authority.CheckDirectory(module).Status.Should().Be(ReleaseInventoryStatus.Mismatch);

        var tampered = File.ReadAllText(path).Replace(read.Digest, new string('0', 64));
        File.WriteAllText(path, tampered);
        ModuleReleaseInventory.TryRead(path, out _, out var tamperError).Should().BeFalse();
        tamperError.Should().Contain("digest");
    }

    [Fact]
    public void ReleaseInventoryDoesNotGrantAuthorityFromDistributionOrDirectoryName()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, SampleId));
        var inventory = ModuleReleaseInventory.Generate(modules, "release-test", "linux-x64");
        var path = Path.Combine(_root, "release-inventory.json");
        inventory.Write(path);
        ModuleReleaseAuthority.TryLoad(path, modules, out var authority, out var loadError)
            .Should().BeTrue(loadError);

        var unrelatedRoot = Directory.CreateDirectory(Path.Combine(_root, "unrelated")).FullName;
        var impostor = CreateModule(Path.Combine(unrelatedRoot, "accounts"), manifest =>
        {
            manifest["id"] = "accounts";
            manifest["distribution"] = "bundled";
        });

        var match = authority!.CheckDirectory(impostor);
        match.IsReleaseMember.Should().BeFalse(
            "manifest distribution and the directory name do not grant release-member authority");
        match.Status.Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);
        match.Reason.Should().Be(ReleaseInventoryReason.OutsideReleaseRoot);
    }

    [Fact]
    public void CatalogStorePinsReadersAndRecoversThePreviousGeneration()
    {
        var store = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var first = ModuleDescriptor.FromManifest(Manifest("first", "1.0.0"));
        var second = ModuleDescriptor.FromManifest(Manifest("second", "1.0.0"));
        var third = ModuleDescriptor.FromManifest(Manifest("third", "1.0.0"));

        var one = store.Publish([first], new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), "gen-one");
        store.TryOpen(out var pinned, out var openError).Should().BeTrue(openError);
        pinned!.Digest.Should().Be(one.Digest);
        var before = pinned.Descriptors.Select(descriptor => descriptor.Id).ToArray();

        store.Publish([first, second], new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), "gen-two");
        store.TryOpen(out var latest, out openError).Should().BeTrue(openError);
        latest!.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("first", "second");
        pinned.Descriptors.Select(descriptor => descriptor.Id).Should().Equal(before,
            "a pinned reader does not follow a pointer swap");

        var twoPath = Path.Combine(store.GenerationDirectory, "gen-two.json");
        File.WriteAllText(twoPath, "{broken");
        store.TryOpen(out _, out var corruptError).Should().BeFalse();
        corruptError.Should().NotBeNull();

        store.Recover(out var recovered, out var recoverError).Should().BeTrue(recoverError);
        recovered!.Generation.Should().Be("gen-one");
        store.TryOpen(out var current, out openError).Should().BeTrue(openError);
        current!.Generation.Should().Be("gen-one");

        store.Publish([first, second, third], new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero), "gen-three");
        store.TryOpenGeneration("gen-two", out _, out var missingError).Should().BeFalse(
            "a damaged generation is never admitted as a readable catalog");
        missingError.Should().NotBeNull();
    }

    [Fact]
    public void CatalogStorePublishIfChangedSkipsUnchangedAndPublishesChanges()
    {
        var store = new ModuleCatalogStore(Path.Combine(_root, "catalog"));
        var firstManifest = Manifest("alpha", "1.0.0");
        var secondManifest = Manifest("beta", "1.0.0");
        var alpha = ModuleDescriptor.FromManifest(firstManifest);
        var beta = ModuleDescriptor.FromManifest(secondManifest);

        var first = store.PublishIfChanged(
            [beta, alpha],
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            "gen-one");
        first.Generation.Should().Be("gen-one");
        first.Descriptors.Select(descriptor => descriptor.Id).Should().Equal("alpha", "beta");
        var pointer = File.ReadAllText(store.CurrentPath);
        Directory.GetFiles(store.GenerationDirectory).Should().HaveCount(1);

        var unchanged = store.PublishIfChanged(
            [
                ModuleDescriptor.FromManifest(firstManifest),
                ModuleDescriptor.FromManifest(secondManifest),
            ],
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            "gen-two");
        unchanged.Should().NotBeNull();
        unchanged.Generation.Should().Be("gen-one");
        unchanged.Digest.Should().Be(first.Digest);
        File.ReadAllText(store.CurrentPath).Should().Be(pointer);
        Directory.GetFiles(store.GenerationDirectory).Should().HaveCount(1);

        var gamma = ModuleDescriptor.FromManifest(Manifest("gamma", "1.0.0"));
        var changed = store.PublishIfChanged(
            [gamma, beta, alpha],
            new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero),
            "gen-two");
        changed.Generation.Should().Be("gen-two");
        changed.Descriptors.Select(descriptor => descriptor.Id)
            .Should().Equal("alpha", "beta", "gamma");
        store.TryOpen(out var current, out var openError).Should().BeTrue(openError);
        current!.Generation.Should().Be("gen-two");

        var pointerBeforeDuplicate = File.ReadAllText(store.CurrentPath);
        var duplicate = () =>
        {
            store.PublishIfChanged([alpha, alpha]);
        };
        duplicate.Should().Throw<InvalidOperationException>(
            "duplicate ids are refused before any generation or pointer is written");
        File.ReadAllText(store.CurrentPath).Should().Be(pointerBeforeDuplicate);
        Directory.GetFiles(store.GenerationDirectory).Should().HaveCount(2);

        var exposed = first.Descriptors as IList<ModuleDescriptor>;
        exposed.Should().NotBeNull("a published snapshot never exposes a mutable list");
        exposed!.IsReadOnly.Should().BeTrue();
        var mutate = () => exposed.Add(alpha);
        mutate.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void CatalogStoreLocationIsOutsideLegacyModuleAndInstallRoots()
    {
        var paths = new ProductPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"),
            Path.Combine(_root, "run"));
        var store = ModuleCatalogStore.ForPaths(paths);

        store.Root.Should().Be(Path.Combine(Path.GetFullPath(paths.Data), "catalog"));
        store.Root.Should().NotStartWith(Path.GetFullPath(paths.UserModules));
        store.Root.Should().NotStartWith(Path.GetFullPath(paths.CliRoot));
        Directory.Exists(paths.UserModules).Should().BeFalse();
    }

    private string CreateModule(
        string target,
        Action<JsonNode>? edit = null)
    {
        Directory.CreateDirectory(target);
        var assembly = Path.Combine(
            target,
            Path.GetFileName(typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location));
        if (!File.Exists(assembly))
            File.Copy(typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location, assembly);
        var manifest = JsonNode.Parse(File.ReadAllText(SampleManifest()))!.AsObject();
        edit?.Invoke(manifest);
        File.WriteAllText(Path.Combine(target, "module.json"), manifest.ToJsonString());
        return target;
    }

    private static ModuleManifest Manifest(string id, string version) =>
        new()
        {
            Id = id,
            Version = version,
            Assembly = id + ".dll",
            Entry = id + ".Entry",
            MinHostApi = 4,
        };

    private static string SampleManifest()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "samples",
                "Re.Sample.ExternalModule",
                "module.json");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("The external sample manifest was not found.");
    }
}
