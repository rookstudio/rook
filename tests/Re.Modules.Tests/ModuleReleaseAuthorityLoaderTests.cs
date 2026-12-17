using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleReleaseAuthorityLoaderTests : IDisposable
{
    private const string ReleaseId = "release-loader-test";
    private const string Rid = "linux-x64";
    private readonly string _root = Directory.CreateTempSubdirectory("rook-release-loader-").FullName;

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
    public void AuthorityAdmitsOnlyTheExactReleaseMember()
    {
        var releaseRoot = ReleaseRoot();
        CreateModule(Path.Combine(releaseRoot, "external-sample"), "external-sample");
        var authority = CreateAuthority(releaseRoot, out _);

        using var loaded = LauncherModuleLoader.Load(
            releaseRoot,
            new ModuleServices(),
            authority: authority);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.ReleaseRefusals.Should().BeEmpty();
        loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
    }

    [Fact]
    public void CopiedIdenticalModuleOutsideReleaseRootIsRefusedRegardlessOfRootOrder()
    {
        var releaseRoot = ReleaseRoot();
        var releaseModule = CreateModule(
            Path.Combine(releaseRoot, "external-sample"),
            "external-sample");
        var authority = CreateAuthority(releaseRoot, out _);
        var userRoot = Directory.CreateDirectory(
            Path.Combine(_root, "user", "modules")).FullName;
        var copied = CopyModule(
            releaseModule,
            Path.Combine(userRoot, "external-sample"));

        using var loaded = LauncherModuleLoader.Load(
            [userRoot, releaseRoot],
            new ModuleServices(),
            authority);

        loaded.Errors.Should().NotBeEmpty();
        loaded.ReleaseRefusals.Should().ContainSingle()
            .Which.Directory.Should().Be(copied);
        loaded.ReleaseRefusals.Single().Status
            .Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);
        loaded.ReleaseRefusals.Single().Reason
            .Should().Be(ReleaseInventoryReason.OutsideReleaseRoot);
        loaded.ReleaseRefusals.Single().Entry.Should().BeNull();
        loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
    }

    [Fact]
    public void ManifestDistributionAndDirectoryNameSpoofIsRefusedAndInvisibleToActiveRoots()
    {
        var releaseRoot = ReleaseRoot();
        CreateModule(Path.Combine(releaseRoot, "external-sample"), "external-sample");
        var authority = CreateAuthority(releaseRoot, out _);
        var spoof = CreateModule(
            Path.Combine(releaseRoot, "accounts"),
            "accounts",
            edit: manifest =>
            {
                manifest["distribution"] = "bundled";
                manifest["schemaVersion"] = 3;
                manifest["contributes"] = JsonNode.Parse(
                    "{\"commandRoots\":[\"spoof-root\"]}");
            });

        // The spoof sorts before the release member and claims the active command root. If it
        // reached the candidate set, ActiveModuleIds would select it and filter out the real
        // release member.
        using var loaded = LauncherModuleLoader.Load(
            releaseRoot,
            new ModuleServices(),
            trustPolicy: null,
            now: null,
            availableModuleIds: null,
            revocations: null,
            snapshotCacheRoot: null,
            activeCommandRoot: "spoof-root",
            authority: authority);

        loaded.ReleaseRefusals.Should().ContainSingle().Which.Directory.Should().Be(spoof);
        loaded.ReleaseRefusals.Single().Status.Should().Be(ReleaseInventoryStatus.NotListed);
        loaded.ReleaseRefusals.Single().Reason.Should().Be(ReleaseInventoryReason.NotListed);
        loaded.ReleaseRefusals.Single().Entry.Should().BeNull();
        loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
    }

    [Fact]
    public void NonHostReleaseRoleReservesTheIdAndPreventsSubstitution()
    {
        var releaseRoot = ReleaseRoot();
        var releaseModule = CreateModule(
            Path.Combine(releaseRoot, "external-sample"),
            "external-sample");
        var inventory = ModuleReleaseInventory.Generate(releaseRoot, ReleaseId, Rid);
        var entry = inventory.Entries.Single(module => module.Id == "external-sample");
        var guestInventory = WithEntries(
            inventory,
            entry with { Role = ModuleReleaseInventoryEntry.GuestRole });
        var guestInventoryPath = Path.Combine(_root, "guest-inventory.json");
        guestInventory.Write(guestInventoryPath);
        ModuleReleaseAuthority.TryLoad(
                guestInventoryPath,
                releaseRoot,
                out var authority,
                out var loadError)
            .Should().BeTrue(loadError);
        var substitute = CopyModule(
            releaseModule,
            Path.Combine(releaseRoot, "external-sample-substitute"));

        using var loaded = LauncherModuleLoader.Load(
            releaseRoot,
            new ModuleServices(),
            authority: authority!);

        loaded.Modules.Should().BeEmpty();
        loaded.ReleaseRefusals.Should().HaveCount(2);
        loaded.ReleaseRefusals.Should().AllSatisfy(refusal =>
        {
            refusal.Status.Should().Be(ReleaseInventoryStatus.Reserved);
            refusal.Reason.Should().Be(ReleaseInventoryReason.NonHostRole);
            refusal.Entry.Should().NotBeNull();
            refusal.Entry!.Id.Should().Be("external-sample");
            refusal.ModuleId.Should().Be("external-sample");
        });
        loaded.ReleaseRefusals.Select(refusal => refusal.Directory)
            .Should().Contain([releaseModule, substitute]);
    }

    [Fact]
    public void MismatchedListedModuleDoesNotFallThroughToAnotherDirectory()
    {
        var releaseRoot = ReleaseRoot();
        var original = CreateModule(
            Path.Combine(releaseRoot, "external-sample"),
            "external-sample");
        var authority = CreateAuthority(releaseRoot, out _);
        // The substitute name sorts first, but a listed id with different content must be
        // refused rather than admitted ahead of the exact release directory.
        var substitute = CreateModule(
            Path.Combine(releaseRoot, "000-substitute"),
            "external-sample",
            version: "9.9.9");

        using (var loaded = LauncherModuleLoader.Load(
                   releaseRoot,
                   new ModuleServices(),
                   authority))
        {
            loaded.ReleaseRefusals.Should().ContainSingle()
                .Which.Directory.Should().Be(substitute);
            var refusal = loaded.ReleaseRefusals.Single();
            refusal.Status.Should().Be(ReleaseInventoryStatus.Mismatch);
            refusal.Reason.Should().Be(ReleaseInventoryReason.VersionMismatch);
            refusal.Entry.Should().NotBeNull();
            refusal.Entry!.Id.Should().Be("external-sample");
            loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
        }

        // With no exact member left, the listed id must stay inert rather than load the
        // substitute.
        var manifestPath = Path.Combine(original, ModuleManifest.FileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["version"] = "9.9.9";
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        using var refused = LauncherModuleLoader.Load(
            releaseRoot,
            new ModuleServices(),
            authority);
        refused.Modules.Should().BeEmpty();
        refused.ReleaseRefusals.Should().HaveCount(2);
        refused.ReleaseRefusals.Should().OnlyContain(refusal =>
            refusal.Status == ReleaseInventoryStatus.Mismatch
            && refusal.Reason == ReleaseInventoryReason.VersionMismatch
            && refusal.Entry != null
            && refusal.Entry.Id == "external-sample");
    }

    [Fact]
    public void DuplicateExactReleaseMatchesAreRefusedRatherThanChosenByRootOrder()
    {
        var releaseRoot = ReleaseRoot();
        var original = CreateModule(
            Path.Combine(releaseRoot, "external-sample"),
            "external-sample");
        var authority = CreateAuthority(releaseRoot, out _);
        var duplicate = CopyModule(
            original,
            Path.Combine(releaseRoot, "z-external-sample-copy"));

        using var loaded = LauncherModuleLoader.Load(
            releaseRoot,
            new ModuleServices(),
            authority);

        loaded.Modules.Should().BeEmpty(
            "a reserved release id admits one directory, not whichever path is visited first");
        loaded.ReleaseRefusals.Select(refusal => refusal.Directory)
            .Should().Contain([original, duplicate]);
        loaded.ReleaseRefusals.Should().OnlyContain(refusal =>
            refusal.Status == ReleaseInventoryStatus.Mismatch
            && refusal.Reason == ReleaseInventoryReason.EntryMismatch
            && refusal.Entry != null
            && refusal.Entry.Id == "external-sample");
    }

    [Fact]
    public void AuthorityNullKeepsTheLegacyDirectoryLoadBehavior()
    {
        using var tree = new TempTree();
        var moduleDirectory = Path.Combine(tree.PathFor("modules"), "external-sample");
        CopySampleModule(moduleDirectory);

        using var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"),
            new ModuleServices(),
            (ModuleReleaseAuthority?)null);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.ReleaseRefusals.Should().BeEmpty();
        loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("external-sample");
    }

    private string ReleaseRoot() =>
        Directory.CreateDirectory(Path.Combine(_root, "release", "modules")).FullName;

    private ModuleReleaseAuthority CreateAuthority(
        string releaseRoot,
        out ModuleReleaseInventory inventory)
    {
        inventory = ModuleReleaseInventory.Generate(releaseRoot, ReleaseId, Rid);
        var inventoryPath = Path.Combine(_root, "release-inventory.json");
        inventory.Write(inventoryPath);
        ModuleReleaseAuthority.TryLoad(
                inventoryPath,
                releaseRoot,
                out var authority,
                out var error)
            .Should().BeTrue(error);
        return authority!;
    }

    private string CreateModule(
        string target,
        string id,
        string version = "1.0.0",
        Action<JsonNode>? edit = null)
    {
        Directory.CreateDirectory(target);
        var assemblySource = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        File.Copy(
            assemblySource,
            Path.Combine(target, Path.GetFileName(assemblySource)),
            overwrite: true);
        var manifest = JsonNode.Parse(File.ReadAllText(SampleManifest()))!.AsObject();
        manifest["id"] = id;
        manifest["version"] = version;
        edit?.Invoke(manifest);
        File.WriteAllText(Path.Combine(target, ModuleManifest.FileName), manifest.ToJsonString());
        return target;
    }

    private static string CopyModule(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
        return target;
    }

    private static ModuleReleaseInventory WithEntries(
        ModuleReleaseInventory source,
        params ModuleReleaseInventoryEntry[] entries) =>
        new(
            source.SchemaVersion,
            source.PolicyVersion,
            source.ReleaseId,
            source.Rid,
            entries,
            string.Empty);

    private static void CopySampleModule(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(
            typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), overwrite: true);
        }
        File.WriteAllText(
            Path.Combine(directory, ModuleManifest.FileName),
            File.ReadAllText(SampleManifest()));
    }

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
