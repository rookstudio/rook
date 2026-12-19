using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Product;
using Re.Testing;

namespace Re.Modules.Tests;

public sealed class OfficialAddonManagementTests : IDisposable
{
    private readonly OfficialAddonTestSupport _support = new();

    public void Dispose() => _support.Dispose();

    [Fact]
    public async Task SignedRegistryInstallPromotesOfficialAddonIntoContentAddressedStore()
    {
        var package = _support.CreatePackage("external-sample", "1.0.0");
        var inventory = _support.CreateInventory([package]);
        var root = Path.Combine(_support.BaseRoot, "install-root");
        var deployment = Deployment(root, inventory);
        var operations = new ModuleManagementOperations(deployment, new ModuleServices());
        var registry = WriteRegistry("first", signed: true, ("external-sample", "1.0.0", null));

        var result = await operations.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message ?? Describe(result));
        var entry = inventory.FindEntry("external-sample")!;
        var treePath = OfficialAddonStore.TreePath(root, entry.TreeDigest, entry.Id);
        Directory.Exists(treePath).Should().BeTrue();
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeFalse(
            "an official add-on is never promoted to a plain user-modules/<id> folder");
        var tree = ModuleFileTree.Inspect(treePath, out var treeError);
        treeError.Should().BeNull();
        tree.Digest.Should().Be(entry.TreeDigest);
        tree.Files.Count.Should().Be(entry.Files);
        tree.TotalBytes.Should().Be(entry.Bytes);
        OfficialAddonStore.TryReadActive(root, "external-sample", out var active, out var activeError)
            .Should().BeTrue(activeError);
        active!.Version.Should().Be("1.0.0");
        active.TreeDigest.Should().Be(entry.TreeDigest);
        active.DescriptorDigest.Should().Be(entry.DescriptorDigest);
        active.PackageDigest.Should().Be(entry.PackageDigest);
        active.InventoryGeneration.Should().Be(inventory.Generation);
        active.Signer.Should().Be(_support.PublisherFingerprint);

        var receipt = ModuleReceiptStore.Read(root, "external-sample")!;
        receipt.Version.Should().Be("1.0.0");
        receipt.DescriptorDigest.Should().Be(entry.DescriptorDigest);
        receipt.TreeDigest.Should().Be(entry.TreeDigest);
        receipt.InventoryGeneration.Should().Be(inventory.Generation);
        receipt.Signer.Should().Be(_support.PublisherFingerprint);
        receipt.ArchiveSha256.Should().Be(
            ModuleTrustVerifier.ComputeSha256(
                Path.Combine(
                    Path.GetDirectoryName(registry)!,
                    "packages",
                    "external-sample-1.0.0.tar.gz")));

        var listed = await operations.ExecuteAsync(
            "module.list",
            new ModuleListInput(Details: true),
            new NoContext(),
            CancellationToken.None);
        listed.Succeeded.Should().BeTrue();
        listed.Fields.Should().Contain(field => field.Label == "external-sample");

        // A local directory install for an approved official add-on id is refused.
        var localRoot = Path.Combine(_support.BaseRoot, "local-root");
        var localOperations = new ModuleManagementOperations(
            Deployment(localRoot, inventory),
            new ModuleServices());
        var local = await localOperations.ExecuteAsync(
            "module.install",
            new ModuleInstallInput(package),
            new NoContext(),
            CancellationToken.None);
        local.Succeeded.Should().BeFalse();
        Describe(local).Should().Contain("signed registry");
        Directory.Exists(Path.Combine(localRoot, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public async Task OfficialAddonUpdateRefusesUnsignedAndCorruptOffersAndRollsBackOnlyApproved()
    {
        var package1 = _support.CreatePackage("external-sample", "1.0.0");
        var package2 = _support.CreatePackage("external-sample", "2.0.0");
        var inventory1 = _support.CreateInventory([package1], generation: 1);
        var root = Path.Combine(_support.BaseRoot, "update-root");
        var operations = new ModuleManagementOperations(
            Deployment(root, inventory1),
            new ModuleServices());
        var registry1 = WriteRegistry("v1", signed: true, ("external-sample", "1.0.0", null));
        var installed = await operations.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry1),
            new NoContext(),
            CancellationToken.None);
        installed.Succeeded.Should().BeTrue(installed.Error?.Message ?? Describe(installed));
        OfficialAddonStore.TryReadActive(root, "external-sample", out var active1, out _)
            .Should().BeTrue();
        active1!.Version.Should().Be("1.0.0");

        // Unsigned registry offer is refused before the active pointer moves.
        var unsignedRegistry = WriteRegistry("v2-unsigned", signed: false, ("external-sample", "2.0.0", null));
        var unsignedUpdate = await operations.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput("external-sample", Registry: unsignedRegistry),
            new NoContext(),
            CancellationToken.None);
        unsignedUpdate.Succeeded.Should().BeFalse();
        Describe(unsignedUpdate).Should().Contain("signed");
        OfficialAddonStore.TryReadActive(root, "external-sample", out var unchanged, out _)
            .Should().BeTrue();
        unchanged!.Version.Should().Be("1.0.0");

        // A corrupt archive digest fails the registry download and leaves the old active intact.
        var corruptRegistry = WriteRegistry(
            "v2-corrupt",
            signed: true,
            ("external-sample", "2.0.0", new string('0', 64)));
        var corruptUpdate = await operations.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput("external-sample", Registry: corruptRegistry),
            new NoContext(),
            CancellationToken.None);
        corruptUpdate.Succeeded.Should().BeFalse();
        OfficialAddonStore.TryReadActive(root, "external-sample", out unchanged, out _)
            .Should().BeTrue();
        unchanged!.Version.Should().Be("1.0.0");

        // Update to the newly approved v2 through --all; the prior record is retained.
        var inventory2 = _support.CreateInventory([package2], generation: 2);
        var deployment2 = Deployment(root, inventory2);
        var operations2 = new ModuleManagementOperations(deployment2, new ModuleServices());
        var registry2 = WriteRegistry("v2", signed: true, ("external-sample", "2.0.0", null));
        var updated = await operations2.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput(All: true, Registry: registry2),
            new NoContext(),
            CancellationToken.None);
        updated.Succeeded.Should().BeTrue(updated.Error?.Message ?? Describe(updated));
        OfficialAddonStore.TryReadActive(root, "external-sample", out var active2, out _)
            .Should().BeTrue();
        active2!.Version.Should().Be("2.0.0");
        Directory.Exists(OfficialAddonStore.TreePath(
                root,
                inventory2.FindEntry("external-sample")!.TreeDigest,
                "external-sample"))
            .Should().BeTrue();
        Directory.Exists(OfficialAddonStore.TreePath(
                root,
                inventory1.FindEntry("external-sample")!.TreeDigest,
                "external-sample"))
            .Should().BeTrue("the previous content-addressed tree stays for an approved rollback");
        Directory.EnumerateFiles(
                OfficialAddonStore.BackupDirectory(root, "external-sample"),
                "*.record.json")
            .Should().ContainSingle();

        // Withdrawal from a higher-generation inventory refuses updates, rollback and local
        // reinstalls while leaving the previously admitted active record bytes untouched.
        var package3 = _support.CreatePackage("external-sample", "3.0.0");
        var withdrawal = _support.CreateInventory([], generation: 3);
        var operationsWithdrawn = new ModuleManagementOperations(
            Deployment(root, withdrawal),
            new ModuleServices());
        var withdrawnRegistry = WriteRegistry(
            "v3-withdrawn",
            signed: true,
            ("external-sample", "3.0.0", null));
        var withdrawnUpdate = await operationsWithdrawn.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput("external-sample", Registry: withdrawnRegistry),
            new NoContext(),
            CancellationToken.None);
        withdrawnUpdate.Succeeded.Should().BeFalse();
        Describe(withdrawnUpdate).Should().Contain("not approved");
        OfficialAddonStore.TryReadActive(root, "external-sample", out unchanged, out _)
            .Should().BeTrue();
        unchanged!.Version.Should().Be("2.0.0");

        var withdrawnRollback = await operationsWithdrawn.ExecuteAsync(
            "module.rollback",
            new ModuleRollbackInput("external-sample"),
            new NoContext(),
            CancellationToken.None);
        withdrawnRollback.Succeeded.Should().BeFalse();
        Describe(withdrawnRollback).Should().Contain("not approved");
        OfficialAddonStore.TryReadActive(root, "external-sample", out unchanged, out _)
            .Should().BeTrue();
        unchanged!.Version.Should().Be("2.0.0");

        var withdrawnLocal = await operationsWithdrawn.ExecuteAsync(
            "module.install",
            new ModuleInstallInput(package1),
            new NoContext(),
            CancellationToken.None);
        withdrawnLocal.Succeeded.Should().BeFalse();
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeFalse();

        // Rollback to v1 is refused while the current inventory approves only v2.
        var refusedRollback = await operations2.ExecuteAsync(
            "module.rollback",
            new ModuleRollbackInput("external-sample"),
            new NoContext(),
            CancellationToken.None);
        refusedRollback.Succeeded.Should().BeFalse();
        Describe(refusedRollback).Should().Contain("inventory");
        OfficialAddonStore.TryReadActive(root, "external-sample", out unchanged, out _)
            .Should().BeTrue();
        unchanged!.Version.Should().Be("2.0.0");

        // A higher-generation inventory approves v1 again; rollback restores that exact tree.
        var inventory3 = _support.CreateInventory([package1], generation: 4);
        var operations3 = new ModuleManagementOperations(
            Deployment(root, inventory3),
            new ModuleServices());
        var rolledBack = await operations3.ExecuteAsync(
            "module.rollback",
            new ModuleRollbackInput("external-sample"),
            new NoContext(),
            CancellationToken.None);
        rolledBack.Succeeded.Should().BeTrue(rolledBack.Error?.Message ?? Describe(rolledBack));
        OfficialAddonStore.TryReadActive(root, "external-sample", out var restored, out _)
            .Should().BeTrue();
        restored!.Version.Should().Be("1.0.0");
        restored.TreeDigest.Should().Be(inventory3.FindEntry("external-sample")!.TreeDigest);
        ModuleReceiptStore.Read(root, "external-sample")!.Version.Should().Be("1.0.0");

        var removeWithoutYes = await operations3.ExecuteAsync(
            "module.remove",
            new ModuleRemoveInput("external-sample"),
            new NoContext(),
            CancellationToken.None);
        removeWithoutYes.Succeeded.Should().BeFalse();
        File.Exists(OfficialAddonStore.ActivePath(root, "external-sample")).Should().BeTrue();

        var removed = await operations3.ExecuteAsync(
            "module.remove",
            new ModuleRemoveInput("external-sample", Yes: true),
            new NoContext(),
            CancellationToken.None);
        removed.Succeeded.Should().BeTrue(removed.Error?.Message ?? Describe(removed));
        File.Exists(OfficialAddonStore.ActivePath(root, "external-sample")).Should().BeFalse();
        Directory.Exists(OfficialAddonStore.TreePath(
                root,
                inventory3.FindEntry("external-sample")!.TreeDigest,
                "external-sample"))
            .Should().BeFalse();
        File.Exists(ModuleReceiptStore.PathFor(root, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public async Task UnsignedRegistryInstallOfOfficialAddonIsRefusedBeforeCommit()
    {
        var package = _support.CreatePackage("external-sample", "1.0.0");
        var inventory = _support.CreateInventory([package]);
        var root = Path.Combine(_support.BaseRoot, "unsigned-root");
        var operations = new ModuleManagementOperations(
            Deployment(root, inventory),
            new ModuleServices());
        var registry = WriteRegistry("unsigned-first", signed: false, ("external-sample", "1.0.0", null));

        var result = await operations.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        Describe(result).Should().Contain("signed");
        File.Exists(OfficialAddonStore.ActivePath(root, "external-sample")).Should().BeFalse();
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public void MalformedActiveRecordIsRefusedWithoutThrowing()
    {
        var root = Path.Combine(_support.BaseRoot, "corrupt-record-root");
        var activeRoot = OfficialAddonStore.ActiveRoot(root);
        Directory.CreateDirectory(activeRoot);
        var path = OfficialAddonStore.ActivePath(root, "external-sample");
        File.WriteAllText(path, "{\"schemaVersion\":1,\"kind\":\"wrong\"}");

        OfficialAddonStore.TryReadActive(
                root,
                "external-sample",
                out var active,
                out var error)
            .Should().BeFalse();
        active.Should().BeNull();
        error.Should().Contain("missing field");

        OfficialAddonStore.ActiveDirectories(root, out var errors).Should().BeEmpty();
        errors.Should().ContainSingle().Which.Should().Contain("missing field");
    }

    [Fact]
    public async Task OfficialAddonWithdrawalRefusesUpdateAndPreservesActiveRecord()
    {
        var package1 = _support.CreatePackage("external-sample", "1.0.0");
        var inventory1 = _support.CreateInventory([package1], generation: 1);
        var root = Path.Combine(_support.BaseRoot, "withdraw-root");
        var operations = new ModuleManagementOperations(
            Deployment(root, inventory1),
            new ModuleServices());
        var registry1 = WriteRegistry("v1-withdraw", signed: true, ("external-sample", "1.0.0", null));
        var installed = await operations.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry1),
            new NoContext(),
            CancellationToken.None);
        installed.Succeeded.Should().BeTrue(Describe(installed));
        OfficialAddonStore.TryReadActive(root, "external-sample", out var before, out _)
            .Should().BeTrue();
        before!.Version.Should().Be("1.0.0");

        var depositPackage = _support.CreatePackage("external-sample", "1.1.0");
        var withdrawal = _support.CreateInventory([], generation: 2);
        var withdrawn = new ModuleManagementOperations(
            Deployment(root, withdrawal),
            new ModuleServices());
        var registry2 = WriteRegistry(
            "v2-withdraw",
            signed: true,
            ("external-sample", "1.1.0", null));
        var update = await withdrawn.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput("external-sample", Registry: registry2),
            new NoContext(),
            CancellationToken.None);
        update.Succeeded.Should().BeFalse();
        Describe(update).Should().Contain("not approved");
        OfficialAddonStore.TryReadActive(root, "external-sample", out var after, out _)
            .Should().BeTrue();
        after!.Version.Should().Be("1.0.0");
        after.TreeDigest.Should().Be(before.TreeDigest);
        var local = await withdrawn.ExecuteAsync(
            "module.install",
            new ModuleInstallInput(depositPackage),
            new NoContext(),
            CancellationToken.None);
        local.Succeeded.Should().BeFalse();
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public async Task AuthorityUnavailableRefusesRegistryMutationOfOfficialHistory()
    {
        var package1 = _support.CreatePackage("external-sample", "1.0.0");
        var package2 = _support.CreatePackage("external-sample", "2.0.0");
        var inventory1 = _support.CreateInventory([package1], generation: 1);
        var root = Path.Combine(_support.BaseRoot, "no-authority-root");
        var operations = new ModuleManagementOperations(
            Deployment(root, inventory1),
            new ModuleServices());
        var registry1 = WriteRegistry("v1-noauth", signed: true, ("external-sample", "1.0.0", null));
        var installed = await operations.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry1),
            new NoContext(),
            CancellationToken.None);
        installed.Succeeded.Should().BeTrue(installed.Error?.Message ?? Describe(installed));

        // Active official record with the inventory authority unavailable (missing/corrupt/expired
        // snapshot or failed authority construction) must not fall through to a plain user dir.
        var unavailable = new ModuleManagementOperations(
            DeploymentWithoutAuthority(root),
            new ModuleServices());
        var registry2 = WriteRegistry("v2-noauth", signed: true, ("external-sample", "2.0.0", null));
        var update = await unavailable.ExecuteAsync(
            "module.registry.update",
            new ModuleRegistryUpdateInput("external-sample", Registry: registry2),
            new NoContext(),
            CancellationToken.None);
        update.Succeeded.Should().BeFalse();
        Describe(update).Should().Contain("inventory is unavailable");
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeFalse();
        OfficialAddonStore.TryReadActive(root, "external-sample", out var active, out _)
            .Should().BeTrue();
        active!.Version.Should().Be("1.0.0");

        // A retained content-addressed tree without an active record is still official history.
        var treeOnlyRoot = Path.Combine(_support.BaseRoot, "tree-history-root");
        var treeOnlyInstall = new ModuleManagementOperations(
            Deployment(treeOnlyRoot, inventory1),
            new ModuleServices());
        var treeOnlyRegistry = WriteRegistry(
            "v1-tree-history",
            signed: true,
            ("external-sample", "1.0.0", null));
        var treeInstalled = await treeOnlyInstall.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: treeOnlyRegistry),
            new NoContext(),
            CancellationToken.None);
        treeInstalled.Succeeded.Should().BeTrue(Describe(treeInstalled));
        File.Delete(OfficialAddonStore.ActivePath(treeOnlyRoot, "external-sample"));
        var treeOnlyUnavailable = new ModuleManagementOperations(
            DeploymentWithoutAuthority(treeOnlyRoot),
            new ModuleServices());
        var treeOnlyInstallAgain = await treeOnlyUnavailable.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: treeOnlyRegistry),
            new NoContext(),
            CancellationToken.None);
        treeOnlyInstallAgain.Succeeded.Should().BeFalse();
        Describe(treeOnlyInstallAgain).Should().Contain("inventory is unavailable");
        Directory.Exists(Path.Combine(treeOnlyRoot, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public async Task RollbackScansAllRetainedRecordsAndRemoveClearsEveryOfficialTree()
    {
        var package1 = _support.CreatePackage("external-sample", "1.0.0");
        var package2 = _support.CreatePackage("external-sample", "2.0.0");
        var package3 = _support.CreatePackage("external-sample", "3.0.0");
        var inventory1 = _support.CreateInventory([package1], generation: 1);
        var root = Path.Combine(_support.BaseRoot, "multi-rollback-root");
        var operations1 = new ModuleManagementOperations(
            Deployment(root, inventory1),
            new ModuleServices());
        var registry1 = WriteRegistry("multi-v1", signed: true, ("external-sample", "1.0.0", null));
        var installed = await operations1.ExecuteAsync(
            "module.registry.install",
            new ModuleRegistryInstallInput("external-sample", Registry: registry1),
            new NoContext(),
            CancellationToken.None);
        installed.Succeeded.Should().BeTrue(Describe(installed));

        var inventory2 = _support.CreateInventory([package2], generation: 2);
        var registry2 = WriteRegistry("multi-v2", signed: true, ("external-sample", "2.0.0", null));
        var update2 = await new ModuleManagementOperations(
                Deployment(root, inventory2),
                new ModuleServices())
            .ExecuteAsync(
                "module.registry.update",
                new ModuleRegistryUpdateInput("external-sample", Registry: registry2),
                new NoContext(),
                CancellationToken.None);
        update2.Succeeded.Should().BeTrue(Describe(update2));

        var inventory3 = _support.CreateInventory([package3], generation: 3);
        var registry3 = WriteRegistry("multi-v3", signed: true, ("external-sample", "3.0.0", null));
        var update3 = await new ModuleManagementOperations(
                Deployment(root, inventory3),
                new ModuleServices())
            .ExecuteAsync(
                "module.registry.update",
                new ModuleRegistryUpdateInput("external-sample", Registry: registry3),
                new NoContext(),
                CancellationToken.None);
        update3.Succeeded.Should().BeTrue(Describe(update3));
        Directory.EnumerateFiles(
                OfficialAddonStore.BackupDirectory(root, "external-sample"),
                "*.record.json")
            .Should().HaveCount(2);

        var inventory4 = _support.CreateInventory([package1], generation: 4);
        var operations4 = new ModuleManagementOperations(
            Deployment(root, inventory4),
            new ModuleServices());
        var rolledBack = await operations4.ExecuteAsync(
            "module.rollback",
            new ModuleRollbackInput("external-sample"),
            new NoContext(),
            CancellationToken.None);
        rolledBack.Succeeded.Should().BeTrue(rolledBack.Error?.Message ?? Describe(rolledBack));
        OfficialAddonStore.TryReadActive(root, "external-sample", out var active, out _)
            .Should().BeTrue();
        active!.Version.Should().Be("1.0.0");

        var storeRoot = OfficialAddonStore.StoreRoot(root);
        Directory.EnumerateDirectories(storeRoot)
            .Should().HaveCount(3);
        var removed = await operations4.ExecuteAsync(
            "module.remove",
            new ModuleRemoveInput("external-sample", Yes: true),
            new NoContext(),
            CancellationToken.None);
        removed.Succeeded.Should().BeTrue(Describe(removed));
        Directory.Exists(storeRoot).Should().BeFalse();
        Directory.Exists(OfficialAddonStore.BackupDirectory(root, "external-sample")).Should().BeFalse();
        File.Exists(OfficialAddonStore.ActivePath(root, "external-sample")).Should().BeFalse();

        // History is cleared: a local install is no longer refused as an official add-on.
        var local = await new ModuleManagementOperations(
                DeploymentWithoutAuthority(root),
                new ModuleServices())
            .ExecuteAsync(
                "module.install",
                new ModuleInstallInput(package1),
                new NoContext(),
                CancellationToken.None);
        local.Succeeded.Should().BeTrue(local.Error?.Message ?? Describe(local));
        Directory.Exists(Path.Combine(root, "external-sample")).Should().BeTrue();
    }

    private ModuleDeployment Deployment(string root, OfficialAddonInventory inventory)
    {
        var enrollment = inventory.Entries.Count == 0
            ? _support.CreateEnrollment(["external-sample"])
            : null;
        var authority = _support.CreateAuthority(inventory, root, enrollment);
        var policy = new ModuleTrustPolicy(
            ModuleTrustMode.Permissive,
            _support.PublisherPublicKeyPath);
        return new ModuleDeployment(root, policy)
        {
            OfficialAddons = authority,
            RegistryTrustKeyPem = _support.PublisherKey.ExportSubjectPublicKeyInfoPem(),
        };
    }

    private ModuleDeployment DeploymentWithoutAuthority(string root)
    {
        var policy = new ModuleTrustPolicy(
            ModuleTrustMode.Permissive,
            _support.PublisherPublicKeyPath);
        return new ModuleDeployment(root, policy)
        {
            RegistryTrustKeyPem = _support.PublisherKey.ExportSubjectPublicKeyInfoPem(),
        };
    }

    private string WriteRegistry(
        string name,
        bool signed,
        params (string Id, string Version, string? ShaOverride)[] offers)
    {
        var directory = Path.Combine(_support.BaseRoot, "registries", name);
        var packages = Path.Combine(directory, "packages");
        Directory.CreateDirectory(packages);
        var entries = new List<ModuleRegistryEntry>();
        foreach (var offer in offers)
        {
            var packageDirectory = Path.Combine(
                _support.BaseRoot,
                "packages",
                offer.Id + "-" + offer.Version);
            var archiveName = offer.Id + "-" + offer.Version + ".tar.gz";
            var archive = Path.Combine(packages, archiveName);
            OfficialAddonTestSupport.CreateArchive(packageDirectory, archive);
            entries.Add(new ModuleRegistryEntry(
                offer.Id,
                offer.Version,
                ModuleKinds.Extension,
                offer.Id,
                "Test official add-on",
                new ModuleRegistryPackage(
                    "packages/" + archiveName,
                    offer.ShaOverride ?? ModuleTrustVerifier.ComputeSha256(archive))));
        }
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRegistryDocument(
            SchemaVersion: ModuleRegistry.CurrentSchemaVersion,
            Name: "Test official registry",
            IssuedAt: now.AddHours(-1),
            ExpiresAt: now.AddDays(1),
            Modules: entries);
        if (signed)
        {
            document = document with
            {
                Signature = Convert.ToBase64String(_support.PublisherKey.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
        }
        var path = Path.Combine(directory, "registry.json");
        File.WriteAllText(path, JsonSerializer.Serialize(document));
        return path;
    }

    private static string Describe(ProductCommandResult result) =>
        string.Join(
            " | ",
            result.Fields
                .Where(field => field.Value is not null)
                .Select(field => $"{field.Label}={field.Value}"));

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.modules.tests");

        public ILogger Log => NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
