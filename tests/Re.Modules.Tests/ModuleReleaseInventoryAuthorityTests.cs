using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleReleaseInventoryAuthorityTests : IDisposable
{
    private const string ReleaseId = "release-test";
    private const string Rid = "linux-x64";
    private readonly string _root = Directory.CreateTempSubdirectory("rook-release-authority-").FullName;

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
    public void InventoryUsesStrictSchemaAndRejectsShapeOrderingAndDigestTamper()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, "beta"), "beta");
        CreateModule(Path.Combine(modules, "alpha"), "alpha");
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);
        inventory.SchemaVersion.Should().Be(ModuleReleaseInventory.CurrentSchemaVersion);
        inventory.PolicyVersion.Should().Be(ModuleReleaseInventory.CurrentPolicyVersion);
        inventory.Entries.Select(entry => entry.Id).Should().Equal("alpha", "beta");
        var path = Path.Combine(_root, "release-inventory.json");
        inventory.Write(path);

        ModuleReleaseInventory.TryRead(path, out var read, out var error).Should().BeTrue(error);
        read.Digest.Should().Be(inventory.Digest);
        read.Entries.Select(entry => entry.Id).Should().Equal("alpha", "beta");

        var reversed = WithEntries(inventory, inventory.Entries.Reverse().ToArray());
        reversed.Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var orderError).Should().BeFalse();
        orderError.Should().Contain("sorted");

        var duplicate = WithEntries(
            inventory,
            inventory.Entries.Append(inventory.Entries[1]).ToArray());
        duplicate.Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var duplicateError).Should().BeFalse();
        duplicateError.Should().Contain("duplicate");

        var unknownField = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        unknownField["extra"] = "field";
        File.WriteAllText(path, unknownField.ToJsonString());
        ModuleReleaseInventory.TryRead(path, out _, out var unknownError).Should().BeFalse();
        unknownError.Should().Contain("unknown field");

        inventory.Write(path);
        var unknownEntryField = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        unknownEntryField["entries"]!.AsArray()[0]!.AsObject()["extra"] = "field";
        File.WriteAllText(path, unknownEntryField.ToJsonString());
        ModuleReleaseInventory.TryRead(path, out _, out var entryFieldError).Should().BeFalse();
        entryFieldError.Should().Contain("unknown field");

        inventory.Write(path);
        var missingField = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        missingField["entries"]!.AsArray()[0]!.AsObject().Remove("policyVersion");
        File.WriteAllText(path, missingField.ToJsonString());
        ModuleReleaseInventory.TryRead(path, out _, out var missingError).Should().BeFalse();
        missingError.Should().Contain("missing required field 'policyVersion'");

        inventory.Write(path);
        var duplicateKey = File.ReadAllText(path).Replace(
            $"\"rid\":\"{Rid}\"",
            $"\"rid\":\"{Rid}\",\"rid\":\"{Rid}\"");
        File.WriteAllText(path, duplicateKey);
        ModuleReleaseInventory.TryRead(path, out _, out var duplicateKeyError).Should().BeFalse();
        duplicateKeyError.Should().Contain("duplicate field");

        inventory.Write(path);
        var tampered = File.ReadAllText(path).Replace(
            inventory.Digest,
            new string('0', 64));
        File.WriteAllText(path, tampered);
        ModuleReleaseInventory.TryRead(path, out _, out var digestError).Should().BeFalse();
        digestError.Should().Contain("digest");
    }

    [Fact]
    public void InventoryEnforcesDigestFormatBoundsAndCanonicalFields()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);
        var entry = inventory.Entries[0];
        var path = Path.Combine(_root, "release-inventory.json");

        WithEntries(inventory, entry with { DescriptorDigest = new string('A', 64) }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var upperError).Should().BeFalse();
        upperError.Should().Contain("descriptorDigest");

        WithEntries(inventory, entry with { TreeDigest = "abc" }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var shortError).Should().BeFalse();
        shortError.Should().Contain("treeDigest");

        WithEntries(inventory, entry with { Files = 0 }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var filesError).Should().BeFalse();
        filesError.Should().Contain("file count");

        WithEntries(inventory, entry with { Bytes = -1 }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var bytesError).Should().BeFalse();
        bytesError.Should().Contain("byte count");

        inventory.Write(path);
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(inventory.Digest, "nothex"));
        ModuleReleaseInventory.TryRead(path, out _, out var digestError).Should().BeFalse();
        digestError.Should().Contain("digest");
    }

    [Fact]
    public void InventoryRejectsLegacySchemaAndUnsupportedPolicy()
    {
        var legacy = Path.Combine(_root, "legacy-inventory.json");
        File.WriteAllText(
            legacy,
            """
            {"schemaVersion":1,"releaseId":"release-test","rid":"linux-x64","entries":[],"digest":"0000000000000000000000000000000000000000000000000000000000000000"}
            """);
        ModuleReleaseInventory.TryRead(legacy, out _, out var legacyError).Should().BeFalse();
        legacyError.Should().Contain("schemaVersion");

        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);
        var path = Path.Combine(_root, "release-inventory.json");

        (inventory with { PolicyVersion = 2 }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var policyError).Should().BeFalse();
        policyError.Should().Contain("policyVersion");

        var entry = inventory.Entries[0];
        WithEntries(inventory, entry with { PolicyVersion = 2 }).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var entryPolicyError).Should().BeFalse();
        entryPolicyError.Should().Contain("policyVersion");
    }

    [Fact]
    public void InventoryRejectsRoleRunnerAndPolicyInconsistency()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);
        var entry = inventory.Entries[0];
        var path = Path.Combine(_root, "release-inventory.json");

        foreach (var (mutated, fragment) in new[]
                 {
                     (entry with { Role = "release-member" }, "role"),
                     (entry with { Role = ModuleReleaseInventoryEntry.DataRole }, "role 'data'"),
                     (entry with { Runner = ModuleReleaseInventoryEntry.DataRunner }, "runner 'managed'"),
                     (entry with { Runner = "native" }, "runner"),
                     (entry with
                     {
                         Role = ModuleReleaseInventoryEntry.DataRole,
                         Runner = ModuleReleaseInventoryEntry.DataRunner,
                         Assembly = "still-code.dll",
                     }, "assembly"),
                 })
        {
            WithEntries(inventory, mutated).Write(path);
            ModuleReleaseInventory.TryRead(path, out _, out var error).Should().BeFalse(
                $"invalid entry must be rejected ({fragment})");
            error.Should().Contain(fragment);
        }

        var guest = entry with { Role = ModuleReleaseInventoryEntry.GuestRole };
        WithEntries(inventory, guest).Write(path);
        ModuleReleaseInventory.TryRead(path, out var guestRead, out var guestError)
            .Should().BeTrue(guestError);
        guestRead.Entries[0].Role.Should().Be(ModuleReleaseInventoryEntry.GuestRole);

        var data = entry with
        {
            Role = ModuleReleaseInventoryEntry.DataRole,
            Runner = ModuleReleaseInventoryEntry.DataRunner,
            Assembly = string.Empty,
            Entry = string.Empty,
        };
        WithEntries(inventory, data).Write(path);
        ModuleReleaseInventory.TryRead(path, out var dataRead, out var dataError)
            .Should().BeTrue(dataError);
        dataRead.Entries[0].Runner.Should().Be(ModuleReleaseInventoryEntry.DataRunner);
    }

    [Fact]
    public void GenerateCapturesTransitiveDependencyClosureAndTryReadEnforcesIt()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        CreateModule(Path.Combine(modules, "gamma"), "gamma");
        CreateModule(Path.Combine(modules, "beta"), "beta", requires: [("gamma", false)]);
        CreateModule(Path.Combine(modules, "alpha"), "alpha", requires: [("beta", false)]);
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);

        var alpha = inventory.Entries.Single(entry => entry.Id == "alpha");
        var beta = inventory.Entries.Single(entry => entry.Id == "beta");
        var gamma = inventory.Entries.Single(entry => entry.Id == "gamma");
        alpha.Dependencies.Should().HaveCount(2);
        alpha.Dependencies.Should().Contain(pin =>
            pin.StartsWith($"beta@1.0.0#{beta.DescriptorDigest}", StringComparison.Ordinal));
        alpha.Dependencies.Should().Contain(pin =>
            pin.StartsWith($"gamma@1.0.0#{gamma.DescriptorDigest}", StringComparison.Ordinal));
        alpha.Dependencies.Should().Equal(
            alpha.Dependencies.OrderBy(pin => pin, StringComparer.Ordinal));
        beta.Dependencies.Should().HaveCount(1);
        beta.Dependencies[0].StartsWith(
            $"gamma@1.0.0#{gamma.DescriptorDigest}",
            StringComparison.Ordinal).Should().BeTrue();
        gamma.Dependencies.Should().BeEmpty();

        var path = Path.Combine(_root, "release-inventory.json");
        inventory.Write(path);
        ModuleReleaseInventory.TryRead(path, out var read, out var readError).Should().BeTrue(readError);
        read.Entries.Single(entry => entry.Id == "alpha").Dependencies
            .Should().Equal(alpha.Dependencies);

        var missingTransitive = alpha with
        {
            Dependencies = alpha.Dependencies
                .Where(pin => !pin.StartsWith("gamma@", StringComparison.Ordinal))
                .ToArray(),
        };
        WithEntries(inventory, missingTransitive, beta, gamma).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var closureError).Should().BeFalse();
        closureError.Should().Contain("dependency closure");

        var wrongDigest = alpha with
        {
            Dependencies = alpha.Dependencies
                .Select(pin => pin.StartsWith("beta@", StringComparison.Ordinal)
                    ? $"beta@1.0.0#{new string('0', 64)}"
                    : pin)
                .ToArray(),
        };
        WithEntries(inventory, wrongDigest, beta, gamma).Write(path);
        ModuleReleaseInventory.TryRead(path, out _, out var pinError).Should().BeFalse();
        pinError.Should().Contain("dependency closure");
    }

    [Fact]
    public void GenerateRejectsMissingRequiredAndCyclicDependencies()
    {
        var missingRoot = Directory.CreateDirectory(Path.Combine(_root, "missing-modules")).FullName;
        CreateModule(Path.Combine(missingRoot, "alpha"), "alpha", requires: [("ghost", false)]);
        Action missing = () => ModuleReleaseInventory.Generate(missingRoot, ReleaseId, Rid);
        missing.Should().Throw<InvalidDataException>().WithMessage("*ghost*");

        var cycleRoot = Directory.CreateDirectory(Path.Combine(_root, "cycle-modules")).FullName;
        CreateModule(Path.Combine(cycleRoot, "alpha"), "alpha", requires: [("beta", false)]);
        CreateModule(Path.Combine(cycleRoot, "beta"), "beta", requires: [("alpha", false)]);
        Action cycle = () => ModuleReleaseInventory.Generate(cycleRoot, ReleaseId, Rid);
        cycle.Should().Throw<InvalidDataException>().WithMessage("*dependency cycle*");
    }

    [Fact]
    public void AuthorityRequiresExactOriginContainmentAndRejectsCopiedPaths()
    {
        var releaseRoot = Directory.CreateDirectory(
            Path.Combine(_root, "release", "modules")).FullName;
        var module = CreateModule(Path.Combine(releaseRoot, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(releaseRoot, ReleaseId, Rid);
        var inventoryPath = Path.Combine(_root, "release-inventory.json");
        inventory.Write(inventoryPath);
        ModuleReleaseAuthority.TryLoad(
                inventoryPath,
                releaseRoot,
                out var authority,
                out var loadError)
            .Should().BeTrue(loadError);
        authority!.CheckDirectory(module).IsReleaseMember.Should().BeTrue();

        var userRoot = Directory.CreateDirectory(Path.Combine(_root, "user-modules")).FullName;
        var copied = CopyModule(module, Path.Combine(userRoot, "external-sample"));
        var copiedMatch = authority.CheckDirectory(copied);
        copiedMatch.IsReleaseMember.Should().BeFalse(
            "identical bytes in a user path have the wrong origin");
        copiedMatch.Status.Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);
        copiedMatch.Reason.Should().Be(ReleaseInventoryReason.OutsideReleaseRoot);
        copiedMatch.Entry.Should().BeNull();

        var renamedCopy = CopyModule(module, Path.Combine(userRoot, "accounts"));
        authority.CheckDirectory(renamedCopy).Status
            .Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);

        var spoof = CreateModule(Path.Combine(userRoot, "accounts"), "accounts", edit: manifest =>
        {
            manifest["distribution"] = "bundled";
        });
        authority.CheckDirectory(spoof).Status
            .Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);

        authority.CheckDirectory(releaseRoot).Status
            .Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);

        var linked = Path.Combine(releaseRoot, "linked");
        try
        {
            Directory.CreateSymbolicLink(linked, copied);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return;
        }
        var linkedMatch = authority.CheckDirectory(linked);
        linkedMatch.IsReleaseMember.Should().BeFalse("a link escaping the release root is refused");
        linkedMatch.Status.Should().Be(ReleaseInventoryStatus.OutsideReleaseRoot);
    }

    [Fact]
    public void AuthorityRejectsDirectoryNameAndDistributionSpoofInsideReleaseRoot()
    {
        var releaseRoot = Directory.CreateDirectory(
            Path.Combine(_root, "release", "modules")).FullName;
        CreateModule(Path.Combine(releaseRoot, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(releaseRoot, ReleaseId, Rid);
        var inventoryPath = Path.Combine(_root, "release-inventory.json");
        inventory.Write(inventoryPath);
        ModuleReleaseAuthority.TryLoad(
                inventoryPath,
                releaseRoot,
                out var authority,
                out var loadError)
            .Should().BeTrue(loadError);

        var spoof = CreateModule(Path.Combine(releaseRoot, "accounts"), "accounts", edit: manifest =>
        {
            manifest["distribution"] = "bundled";
        });
        var spoofMatch = authority!.CheckDirectory(spoof);
        spoofMatch.IsReleaseMember.Should().BeFalse(
            "the directory name and distribution claim are not inventory entries");
        spoofMatch.Status.Should().Be(ReleaseInventoryStatus.NotListed);
        spoofMatch.Entry.Should().BeNull();
    }

    [Fact]
    public void AuthorityReservesListedIdsForMismatchAndNonHostRoles()
    {
        var releaseRoot = Directory.CreateDirectory(
            Path.Combine(_root, "release", "modules")).FullName;
        var module = CreateModule(Path.Combine(releaseRoot, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(releaseRoot, ReleaseId, Rid);
        var inventoryPath = Path.Combine(_root, "release-inventory.json");
        inventory.Write(inventoryPath);
        ModuleReleaseAuthority.TryLoad(
                inventoryPath,
                releaseRoot,
                out var hostAuthority,
                out var hostLoadError)
            .Should().BeTrue(hostLoadError);
        hostAuthority!.IsReservedId("external-sample").Should().BeTrue();
        hostAuthority.FindEntry("external-sample").Should().NotBeNull();

        var mismatched = CreateModule(
            Path.Combine(releaseRoot, "copied"),
            "external-sample",
            version: "9.9.9");
        var mismatch = hostAuthority.CheckDirectory(mismatched);
        mismatch.IsReleaseMember.Should().BeFalse();
        mismatch.Status.Should().Be(ReleaseInventoryStatus.Mismatch,
            "a listed id with different bytes must never fall through to another package");
        mismatch.Entry.Should().NotBeNull();
        mismatch.Entry!.Id.Should().Be("external-sample");
        mismatch.Reason.Should().Be(ReleaseInventoryReason.VersionMismatch);

        var unlisted = CreateModule(Path.Combine(releaseRoot, "unlisted"), "unlisted");
        var unlistedMatch = hostAuthority.CheckDirectory(unlisted);
        unlistedMatch.IsReleaseMember.Should().BeFalse();
        unlistedMatch.Status.Should().Be(ReleaseInventoryStatus.NotListed);
        unlistedMatch.Entry.Should().BeNull();

        var entry = inventory.Entries[0];
        var guestPath = Path.Combine(_root, "guest-inventory.json");
        WithEntries(
                inventory,
                entry with { Role = ModuleReleaseInventoryEntry.GuestRole })
            .Write(guestPath);
        ModuleReleaseAuthority.TryLoad(
                guestPath,
                releaseRoot,
                out var guestAuthority,
                out var guestLoadError)
            .Should().BeTrue(guestLoadError);
        var guestMatch = guestAuthority!.CheckDirectory(module);
        guestMatch.IsReleaseMember.Should().BeFalse();
        guestMatch.Status.Should().Be(ReleaseInventoryStatus.Reserved);
        guestMatch.Reason.Should().Be(ReleaseInventoryReason.NonHostRole);
        guestMatch.Entry.Should().NotBeNull();

        var dataPath = Path.Combine(_root, "data-inventory.json");
        WithEntries(
                inventory,
                entry with
                {
                    Role = ModuleReleaseInventoryEntry.DataRole,
                    Runner = ModuleReleaseInventoryEntry.DataRunner,
                    Assembly = string.Empty,
                    Entry = string.Empty,
                })
            .Write(dataPath);
        ModuleReleaseAuthority.TryLoad(
                dataPath,
                releaseRoot,
                out var dataAuthority,
                out var dataLoadError)
            .Should().BeTrue(dataLoadError);
        var dataMatch = dataAuthority!.CheckDirectory(module);
        dataMatch.IsReleaseMember.Should().BeFalse();
        dataMatch.Status.Should().Be(ReleaseInventoryStatus.Reserved);
        dataMatch.Reason.Should().Be(ReleaseInventoryReason.NonHostRole);
        dataMatch.Entry.Should().NotBeNull();

        ModuleReleaseInventory.TryRead(inventoryPath, out var parsed, out var parseError)
            .Should().BeTrue(parseError);
        parsed.Digest.Should().Be(inventory.Digest);
    }

    [Fact]
    public void AuthorityLoadFailsClosedOnLegacyInventoryAndMissingReleaseRoot()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "modules")).FullName;
        var legacy = Path.Combine(_root, "legacy.json");
        File.WriteAllText(
            legacy,
            """
            {"schemaVersion":1,"releaseId":"release-test","rid":"linux-x64","entries":[],"digest":"0000000000000000000000000000000000000000000000000000000000000000"}
            """);
        ModuleReleaseAuthority.TryLoad(
                legacy,
                modules,
                out var authority,
                out var error)
            .Should().BeFalse();
        authority.Should().BeNull();
        error.Should().Contain("schemaVersion");

        CreateModule(Path.Combine(modules, "external-sample"), "external-sample");
        var inventory = ModuleReleaseInventory.Generate(modules, ReleaseId, Rid);
        var path = Path.Combine(_root, "release-inventory.json");
        inventory.Write(path);
        ModuleReleaseAuthority.TryLoad(
                path,
                Path.Combine(_root, "missing-release-root"),
                out authority,
                out error)
            .Should().BeFalse();
        authority.Should().BeNull();
        error.Should().Contain("does not exist");
    }

    private string CreateModule(
        string target,
        string id,
        string version = "1.0.0",
        (string Id, bool Optional)[]? requires = null,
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
        if (requires is not null)
        {
            manifest["schemaVersion"] = ModuleManifest.RequirementsSchemaVersion;
            var items = new JsonArray();
            foreach (var requirement in requires)
            {
                items.Add(new JsonObject
                {
                    ["id"] = requirement.Id,
                    ["range"] = "*",
                    ["optional"] = requirement.Optional,
                });
            }
            manifest["requires"] = items;
        }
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
