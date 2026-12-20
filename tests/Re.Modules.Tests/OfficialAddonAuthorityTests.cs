using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class OfficialAddonAuthorityTests : IDisposable
{
    private readonly OfficialAddonTestSupport _support = new();

    public void Dispose() => _support.Dispose();

    [Fact]
    public void InventoryIsStrictCanonicalAndBindsRoleHostRidAndClosure()
    {
        var beta = _support.CreatePackage("beta");
        var alpha = _support.CreatePackage(
            "alpha",
            requires: [("beta", "*", false)]);
        var inventory = _support.CreateInventory([alpha, beta]);

        inventory.SchemaVersion.Should().Be(OfficialAddonInventory.CurrentSchemaVersion);
        inventory.Kind.Should().Be(OfficialAddonInventory.KindValue);
        inventory.Channel.Should().Be("stable");
        inventory.Generation.Should().Be(1);
        inventory.HostContractVersion.Should().Be(ModuleContract.Version);
        inventory.Rid.Should().Be(OfficialAddonHost.Rid);
        inventory.Entries.Select(entry => entry.Id).Should().Equal("alpha", "beta");
        inventory.Entries.Should().OnlyContain(entry =>
            entry.Role == OfficialAddonInventoryEntry.OfficialAddonRole
            && OfficialAddonInventory.IsLowerHexDigest(entry.PackageDigest)
            && OfficialAddonInventory.IsLowerHexDigest(entry.DescriptorDigest)
            && OfficialAddonInventory.IsLowerHexDigest(entry.TreeDigest)
            && entry.Files == 2
            && entry.MinHostApi == 5);
        var alphaEntry = inventory.FindEntry("alpha")!;
        var betaEntry = inventory.FindEntry("beta")!;
        alphaEntry.Dependencies.Should().Equal(
            $"beta@{betaEntry.Version}#{betaEntry.DescriptorDigest}");
        betaEntry.Dependencies.Should().BeEmpty();

        var path = Path.Combine(_support.BaseRoot, "official-addons.json");
        inventory.Write(path);
        var bytes = File.ReadAllBytes(path);
        bytes.Should().Equal(inventory.WriteBytes());
        OfficialAddonInventory.TryRead(path, out var parsed, out var error)
            .Should().BeTrue(error);
        parsed!.Digest.Should().Be(inventory.Digest);

        var unknown = JsonNode.Parse(bytes)!.AsObject();
        unknown["extra"] = true;
        File.WriteAllText(path, unknown.ToJsonString());
        OfficialAddonInventory.TryRead(path, out _, out var unknownError).Should().BeFalse();
        unknownError.Should().Contain("unknown field");

        File.WriteAllBytes(path, bytes);
        var role = JsonNode.Parse(bytes)!.AsObject();
        role["entries"]![0]!.AsObject()["role"] = "host";
        File.WriteAllText(path, role.ToJsonString());
        OfficialAddonInventory.TryRead(path, out _, out var roleError).Should().BeFalse();
        roleError.Should().Contain("role");

        File.WriteAllBytes(path, bytes);
        var host = JsonNode.Parse(bytes)!.AsObject();
        host["hostContractVersion"] = 4;
        File.WriteAllText(path, host.ToJsonString());
        OfficialAddonInventory.TryRead(path, out _, out var hostError).Should().BeFalse();
        hostError.Should().Contain("hostContractVersion");

        File.WriteAllText(path, Encoding.UTF8.GetString(bytes).Replace("\"kind\":", " \"kind\":"));
        OfficialAddonInventory.TryRead(path, out _, out var canonicalError).Should().BeFalse();
        canonicalError.Should().Contain("canonical");

        File.WriteAllText(
            path,
            Encoding.UTF8.GetString(bytes).Replace("\"kind\":", "\"kind\":\"x\",\"kind\":"));
        OfficialAddonInventory.TryRead(path, out _, out var duplicateKeyError).Should().BeFalse();
        duplicateKeyError.Should().Contain("duplicate");

        File.WriteAllText(path, Encoding.UTF8.GetString(bytes).Replace(inventory.Digest, new string('0', 64)));
        OfficialAddonInventory.TryRead(path, out _, out var digestError).Should().BeFalse();
        digestError.Should().Contain("digest");

        var reversed = inventory with { Entries = inventory.Entries.Reverse().ToArray() };
        reversed.Write(path);
        OfficialAddonInventory.TryRead(path, out _, out var orderError).Should().BeFalse();
        orderError.Should().Contain("sorted");

        var duplicate = inventory with { Entries = [.. inventory.Entries, inventory.Entries[0]] };
        duplicate.Write(path);
        OfficialAddonInventory.TryRead(path, out _, out var duplicateError).Should().BeFalse();
        duplicateError.Should().Contain("duplicate");

        var roleMutation = inventory with
        {
            Entries =
            [
                alphaEntry with { Role = "guest" },
                betaEntry,
            ],
        };
        roleMutation.Write(path);
        OfficialAddonInventory.TryRead(path, out _, out var roleMutationError).Should().BeFalse();
        roleMutationError.Should().Contain("role");

        Action reserved = () => _support.CreateInventory(
            [alpha, beta],
            reservedIds: new HashSet<string>(StringComparer.Ordinal) { "alpha" });
        reserved.Should().Throw<InvalidDataException>().WithMessage("*reserved*");

        Action duplicateAllowlist = () => _support.CreateInventory([alpha, alpha]);
        duplicateAllowlist.Should().Throw<InvalidDataException>().WithMessage("*duplicate*");
    }

    [Fact]
    public void InventorySignatureAcceptsOnlyUpdateAnchorsAndRotationNext()
    {
        var alpha = _support.CreatePackage("alpha");
        var inventory = _support.CreateInventory([alpha]);
        var primary = OfficialAddonSignatures.Sign(inventory, _support.UpdateKey);
        var next = OfficialAddonSignatures.Sign(inventory, _support.PreviousUpdateKey);

        OfficialAddonSignatures.Verify(inventory, primary, null, [_support.UpdateKey])
            .Should().BeNull();
        OfficialAddonSignatures.Verify(inventory, next, null, [_support.UpdateKey])
            .Should().NotBeNull();
        OfficialAddonSignatures.Verify(inventory, primary, next, [_support.UpdateKey])
            .Should().BeNull();
        OfficialAddonSignatures.Verify(inventory, primary, next, [_support.PreviousUpdateKey])
            .Should().BeNull();
        OfficialAddonSignatures.Verify(
                inventory,
                OfficialAddonSignatures.Sign(inventory, _support.PublisherKey),
                null,
                [_support.UpdateKey])
            .Should().Contain("does not match");
        OfficialAddonSignatures.Verify(
                inventory,
                OfficialAddonSignatures.Sign(inventory, _support.EnrollmentKey),
                null,
                [_support.UpdateKey])
            .Should().NotBeNull();
        OfficialAddonSignatures.Verify(inventory, null, null, [_support.UpdateKey])
            .Should().Contain("missing");
        OfficialAddonSignatures.Verify(inventory, primary, null, [])
            .Should().Contain("no update trust anchor");

        var rotated = OfficialAddonInventory.GenerateFromDirectories(
            [alpha],
            "stable",
            2,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1),
            OfficialAddonHost.Rid,
            trustPolicy: _support.PinnedPolicy);
        OfficialAddonSignatures.Verify(
                rotated,
                OfficialAddonSignatures.Sign(rotated, _support.PreviousUpdateKey),
                OfficialAddonSignatures.Sign(rotated, _support.UpdateKey),
                [_support.UpdateKey, _support.PreviousUpdateKey])
            .Should().BeNull();
    }

    [Fact]
    public void CacheAcceptsVerifiesWatermarkAndRepairsCrashGap()
    {
        var alpha = _support.CreatePackage("alpha");
        var inventory = _support.CreateInventory([alpha]);
        var now = DateTimeOffset.UtcNow;
        var signature = _support.SignInventory(inventory);
        var accepted = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            inventory.WriteBytes(),
            signature,
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        accepted.Success.Should().BeTrue(accepted.Error);
        accepted.Updated.Should().BeTrue();

        var paths = OfficialAddonCachePaths.ForDataRoot(_support.BaseRoot, "stable");
        paths.SnapshotPath.Should().Contain(Path.Combine("trust", "official-addons", "stable"));
        File.Exists(paths.SnapshotPath).Should().BeTrue();
        File.Exists(paths.PrimarySignaturePath).Should().BeTrue();
        File.Exists(paths.WatermarkPath).Should().BeTrue();
        File.Exists(paths.NextSignaturePath).Should().BeFalse();
        OfficialAddonWatermark.TryRead(paths.WatermarkPath, out var watermark, out var watermarkError)
            .Should().BeTrue(watermarkError);
        watermark!.Channel.Should().Be("stable");
        watermark.Generation.Should().Be(1);
        watermark.Digest.Should().Be(inventory.Digest);

        var read = OfficialAddonCache.ReadCached(
            _support.BaseRoot,
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        read.IsValid.Should().BeTrue(read.Error);
        read.Inventory!.Digest.Should().Be(inventory.Digest);

        // Crash between promoting a newer signed snapshot and rewriting the watermark:
        // startup accepts the verified snapshot and repairs the watermark.
        var nextInventory = _support.CreateInventory([alpha], generation: 2);
        nextInventory.Write(paths.SnapshotPath);
        File.WriteAllBytes(paths.PrimarySignaturePath, _support.SignInventory(nextInventory));
        var recovered = OfficialAddonCache.ReadCached(
            _support.BaseRoot,
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now,
            repairWatermark: true);
        recovered.IsValid.Should().BeTrue(recovered.Error);
        recovered.Inventory!.Generation.Should().Be(2);
        OfficialAddonWatermark.TryRead(paths.WatermarkPath, out var repaired, out _)
            .Should().BeTrue();
        repaired!.Generation.Should().Be(2);
        repaired.Digest.Should().Be(nextInventory.Digest);
    }

    [Fact]
    public void CacheRejectsRollbackConflictExpiryFutureRidAbiAndTampering()
    {
        var alpha = _support.CreatePackage("alpha");
        var now = DateTimeOffset.UtcNow;
        var gen1 = _support.CreateInventory([alpha], generation: 1);
        var gen2 = _support.CreateInventory([alpha], generation: 2);
        var gen2Conflict = _support.CreateInventory(
            [alpha],
            generation: 2,
            issuedAt: now.AddHours(-2));
        gen2Conflict.Digest.Should().NotBe(gen2.Digest);
        var expired = _support.CreateInventory(
            [alpha],
            generation: 3,
            issuedAt: now.AddHours(-2),
            expiresAt: now.AddMinutes(-1));
        var future = _support.CreateInventory(
            [alpha],
            generation: 3,
            issuedAt: now.AddHours(1),
            expiresAt: now.AddDays(2));
        var wrongRid = OfficialAddonInventory.GenerateFromDirectories(
            [alpha],
            "stable",
            3,
            now.AddHours(-1),
            now.AddDays(1),
            "win-x64",
            trustPolicy: _support.PinnedPolicy);
        var gen3 = _support.CreateInventory([alpha], generation: 3);

        OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen1.WriteBytes(),
            _support.SignInventory(gen1),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now).Success.Should().BeTrue();
        var accepted2 = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen2.WriteBytes(),
            _support.SignInventory(gen2),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        accepted2.Success.Should().BeTrue(accepted2.Error);
        accepted2.Updated.Should().BeTrue();

        var rollback = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen1.WriteBytes(),
            _support.SignInventory(gen1),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        rollback.Success.Should().BeFalse();
        rollback.Error.Should().Contain("older");

        var conflict = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen2Conflict.WriteBytes(),
            _support.SignInventory(gen2Conflict),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        conflict.Success.Should().BeFalse();
        conflict.Error.Should().Contain("conflicts");

        var stale = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            expired.WriteBytes(),
            _support.SignInventory(expired),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        stale.Success.Should().BeFalse();
        stale.Error.Should().Contain("expired");

        var futureResult = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            future.WriteBytes(),
            _support.SignInventory(future),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        futureResult.Success.Should().BeFalse();
        futureResult.Error.Should().Contain("future");

        var rid = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            wrongRid.WriteBytes(),
            _support.SignInventory(wrongRid),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        rid.Success.Should().BeFalse();
        rid.Error.Should().Contain("RID");

        var abi = gen3 with { HostContractVersion = 4 };
        var abiResult = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            abi.WriteBytes(),
            _support.SignInventory(abi),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        abiResult.Success.Should().BeFalse();
        abiResult.Error.Should().Contain("contract version");

        var wrongSignature = OfficialAddonCache.Accept(
            _support.BaseRoot,
            "stable",
            gen3.WriteBytes(),
            OfficialAddonSignatures.Sign(gen3, _support.PublisherKey),
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        wrongSignature.Success.Should().BeFalse();
        wrongSignature.Error.Should().Contain("signature");

        var paths = OfficialAddonCachePaths.ForDataRoot(_support.BaseRoot, "stable");
        File.WriteAllBytes(paths.PrimarySignaturePath, [1, 2, 3, 4]);
        var tampered = OfficialAddonCache.ReadCached(
            _support.BaseRoot,
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        tampered.IsValid.Should().BeFalse();
        tampered.Error.Should().Contain("signature");

        var missing = OfficialAddonCache.ReadCached(
            Path.Combine(_support.BaseRoot, "empty-data"),
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        missing.State.Should().Be(OfficialAddonCacheState.Missing);
    }

    [Fact]
    public async Task RefreshServiceFetchesLocalSignedSnapshotAndSerializes()
    {
        var alpha = _support.CreatePackage("alpha");
        var now = DateTimeOffset.UtcNow;
        var inventory = _support.CreateInventory([alpha], generation: 3);
        var sourceDirectory = Path.Combine(_support.BaseRoot, "feed");
        Directory.CreateDirectory(sourceDirectory);
        var source = Path.Combine(sourceDirectory, OfficialAddonInventory.FileName);
        inventory.Write(source);
        File.WriteAllBytes(
            source + OfficialAddonInventory.SignatureSuffix,
            _support.SignInventory(inventory));
        var dataRoot = Path.Combine(_support.BaseRoot, "data");
        using var service = new OfficialAddonRefreshService(
            dataRoot,
            "stable",
            source,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            clock: () => now);

        var first = await service.RefreshAsync();
        first.Success.Should().BeTrue(first.Error);
        first.Updated.Should().BeTrue();
        first.Inventory!.Digest.Should().Be(inventory.Digest);
        var second = await service.RefreshAsync();
        second.Success.Should().BeTrue(second.Error);
        second.Updated.Should().BeFalse();

        // A failed verification never displaces the previously accepted cache.
        var bad = _support.CreateInventory([alpha], generation: 4);
        bad.Write(source);
        File.WriteAllBytes(
            source + OfficialAddonInventory.SignatureSuffix,
            OfficialAddonSignatures.Sign(bad, _support.PublisherKey));
        var failed = await service.RefreshAsync();
        failed.Success.Should().BeFalse();
        failed.Error.Should().Contain("signature");
        var cached = OfficialAddonCache.ReadCached(
            dataRoot,
            "stable",
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [_support.UpdateKey],
            now);
        cached.IsValid.Should().BeTrue(cached.Error);
        cached.Inventory!.Generation.Should().Be(3);

        var newer = _support.CreateInventory([alpha], generation: 4);
        newer.Write(source);
        File.WriteAllBytes(
            source + OfficialAddonInventory.SignatureSuffix,
            _support.SignInventory(newer));
        var concurrent = await Task.WhenAll(
            service.RefreshAsync(),
            service.RefreshAsync(),
            service.RefreshAsync());
        concurrent.Should().OnlyContain(result => result.Success);
        concurrent.Count(result => result.Updated).Should().Be(1);
        concurrent.Should().OnlyContain(result => result.Inventory!.Generation == 4);
    }

    [Fact]
    public void LoaderAdmitsSignedOfficialAddonAndDependencyClosureFromContentAddressedStore()
    {
        var beta = _support.CreatePackage(
            "external-conflict",
            moduleType: typeof(Re.Sample.ExternalModule.ConflictingPluginModule));
        var alpha = _support.CreatePackage(
            "external-sample",
            requires: [("external-conflict", "*", false)]);
        var inventory = _support.CreateInventory([alpha, beta]);
        var userRoot = Path.Combine(_support.BaseRoot, "user-modules");
        _support.InstallIntoStore(userRoot, [alpha, beta], inventory);
        var officialAuthority = _support.CreateAuthority(inventory, userRoot);

        var bundled = _support.CreatePackage(
            "settings-probe",
            moduleType: typeof(Re.Sample.DynamicModule.SettingsProbeModule));
        var releaseRoot = Path.Combine(_support.BaseRoot, "release", "modules");
        Directory.CreateDirectory(releaseRoot);
        OfficialAddonTestSupport.CopyDirectory(bundled, Path.Combine(releaseRoot, "settings-probe"));
        var releaseInventory = ModuleReleaseInventory.Generate(
            releaseRoot,
            "release-test",
            OfficialAddonHost.Rid);
        var releaseInventoryPath = Path.Combine(_support.BaseRoot, "release-inventory.json");
        releaseInventory.Write(releaseInventoryPath);
        ModuleReleaseAuthority.TryLoad(
                releaseInventoryPath,
                releaseRoot,
                out var releaseAuthority,
                out var releaseError)
            .Should().BeTrue(releaseError);

        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        using var loaded = LauncherModuleLoader.Load(
            [releaseRoot, userRoot],
            services,
            authority: releaseAuthority,
            trustPolicy: _support.Policy,
            officialAddonAuthority: officialAuthority);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.OfficialAddonRefusals.Should().BeEmpty();
        loaded.ReleaseRefusals.Should().BeEmpty();
        loaded.Modules.Select(module => module.Module.Id)
            .Should().Equal("settings-probe", "external-conflict", "external-sample");
        loaded.Modules.Should().OnlyContain(module =>
            module.Verification == ModuleVerification.Signed);
    }

    [Fact]
    public void LoaderRefusesPlainCopyTamperingAndUnlistedStoreEntry()
    {
        var alpha = _support.CreatePackage("alpha");
        var inventory = _support.CreateInventory([alpha]);

        // Plain user-modules/<id> copy of an approved official add-on id is refused.
        var plainRoot = Path.Combine(_support.BaseRoot, "plain-root");
        var plainAuthority = _support.CreateAuthority(inventory, plainRoot);
        OfficialAddonTestSupport.CopyDirectory(alpha, Path.Combine(plainRoot, "alpha"));
        using (var plain = LauncherModuleLoader.Load(
                   plainRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: plainAuthority))
        {
            plain.Modules.Should().BeEmpty();
            plain.OfficialAddonRefusals.Should().ContainSingle()
                .Which.Reason.Should().Be(OfficialAddonAdmissionReason.PlainCopy);
        }

        // A tampered/unlisted file in the content-addressed tree fails before any CLR probing.
        var userRoot = Path.Combine(_support.BaseRoot, "store-root");
        _support.InstallIntoStore(userRoot, [alpha], inventory);
        var officialAuthority = _support.CreateAuthority(inventory, userRoot);
        var entry = inventory.FindEntry("alpha")!;
        var treePath = OfficialAddonStore.TreePath(userRoot, entry.TreeDigest, entry.Id);
        File.WriteAllText(Path.Combine(treePath, "unlisted.txt"), "tampered");
        using (var tampered = LauncherModuleLoader.Load(
                   userRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: officialAuthority))
        {
            tampered.Modules.Should().BeEmpty();
            tampered.Errors.Should().NotBeEmpty();
            tampered.OfficialAddonRefusals.Should().NotBeEmpty();
        }

        // A signed module with an active store record but no inventory entry is refused.
        var rogue = _support.CreatePackage("rogue");
        var rogueRoot = Path.Combine(_support.BaseRoot, "rogue-root");
        _support.InstallIntoStore(rogueRoot, [rogue], inventory: null);
        var rogueAuthority = _support.CreateAuthority(inventory, rogueRoot);
        using (var unlisted = LauncherModuleLoader.Load(
                   rogueRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: rogueAuthority))
        {
            unlisted.Modules.Should().BeEmpty();
            unlisted.OfficialAddonRefusals.Should().ContainSingle()
                .Which.Status.Should().Be(OfficialAddonAdmissionStatus.NotListed);
        }
    }

    [Fact]
    public void LoaderRefusesWrongEnrollmentPublisherNamespaceAuthorityAndExpiry()
    {
        var alpha = _support.CreatePackage("alpha");
        var inventory = _support.CreateInventory([alpha]);
        var userRoot = Path.Combine(_support.BaseRoot, "enrollment-root");
        _support.InstallIntoStore(userRoot, [alpha], inventory);

        // Wrong publisher fingerprint.
        var wrongPublisherEnrollment = _support.CreateEnrollment(
            ["alpha"],
            publisherKey: _support.UpdateKey);
        var wrongPublisherAuthority = _support.CreateAuthority(
            inventory,
            userRoot,
            wrongPublisherEnrollment);
        using (var loaded = LauncherModuleLoader.Load(
                   userRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: wrongPublisherAuthority))
        {
            loaded.Modules.Should().BeEmpty();
            loaded.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.EnrollmentPublisherMismatch);
        }

        // Wrong namespace.
        Action wrongNamespace = () => _support.CreateAuthority(
            inventory,
            userRoot,
            _support.CreateEnrollment(["other"]));
        wrongNamespace.Should().Throw<InvalidOperationException>()
            .WithMessage("*outside the official enrollment namespaces*");

        // Wrong authority.
        Action wrongAuthority = () => _support.CreateAuthority(
            inventory,
            userRoot,
            _support.CreateEnrollment(["alpha"], authority: "community"));
        wrongAuthority.Should().Throw<InvalidOperationException>()
            .WithMessage("*no official domain*");

        // Expired enrollment is refused at admission.
        var now = DateTimeOffset.UtcNow;
        var expiredEnrollment = _support.CreateEnrollment(
            ["alpha"],
            issuedAt: now.AddDays(-2),
            expiresAt: now.AddHours(-1));
        var expiredAuthority = _support.CreateAuthority(inventory, userRoot, expiredEnrollment);
        var beta = _support.CreatePackage("beta");
        var expiredInventory = _support.CreateInventory(
            [alpha],
            issuedAt: now.AddHours(-2),
            expiresAt: now.AddMinutes(-1));
        var expiredInventoryAuthority = _support.CreateAuthority(expiredInventory, userRoot);
        using (var staleEnrollment = LauncherModuleLoader.Load(
                   userRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   now: now,
                   officialAddonAuthority: expiredAuthority))
        {
            staleEnrollment.Modules.Should().BeEmpty();
            staleEnrollment.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.EnrollmentStale);
        }
        using (var staleInventory = LauncherModuleLoader.Load(
                   userRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   now: now,
                   officialAddonAuthority: expiredInventoryAuthority))
        {
            staleInventory.Modules.Should().BeEmpty();
            staleInventory.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.InventoryInvalid);
        }
        _ = beta;
    }

    [Fact]
    public void AuthorityRejectsWrongRidAbiReservedIdAndDuplicate()
    {
        var alpha = _support.CreatePackage("alpha");
        var wrongRid = OfficialAddonInventory.GenerateFromDirectories(
            [alpha],
            "stable",
            1,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1),
            "win-x64",
            trustPolicy: _support.PinnedPolicy);
        OfficialAddonAuthority.TryCreate(
                wrongRid,
                _support.BaseRoot,
                _support.CreateEnrollment(["alpha"]),
                null,
                out var ridAuthority,
                out var ridError)
            .Should().BeFalse();
        ridAuthority.Should().BeNull();
        ridError.Should().Contain("RID");

        var inventory = _support.CreateInventory([alpha]);
        var wrongAbi = inventory with { HostContractVersion = 4 };
        OfficialAddonAuthority.TryCreate(
                wrongAbi,
                _support.BaseRoot,
                _support.CreateEnrollment(["alpha"]),
                null,
                out var abiAuthority,
                out var abiError)
            .Should().BeFalse();
        abiAuthority.Should().BeNull();
        abiError.Should().Contain("contract version");

        OfficialAddonAuthority.TryCreate(
                inventory,
                _support.BaseRoot,
                _support.CreateEnrollment(["alpha"]),
                new HashSet<string>(StringComparer.Ordinal) { "alpha" },
                out var reservedAuthority,
                out var reservedError)
            .Should().BeFalse();
        reservedAuthority.Should().BeNull();
        reservedError.Should().Contain("reserved");

        var duplicateInventory = inventory with
        {
            Entries = [inventory.Entries[0], inventory.Entries[0]],
        };
        OfficialAddonAuthority.TryCreate(
                duplicateInventory,
                _support.BaseRoot,
                _support.CreateEnrollment(["alpha"]),
                null,
                out var duplicateAuthority,
                out var duplicateError)
            .Should().BeFalse();
        duplicateAuthority.Should().BeNull();
        duplicateError.Should().Contain("duplicate");
    }

    [Fact]
    public void LoaderRefusesRevocationGateAndUnresolvedDependencyClosure()
    {
        var beta = _support.CreatePackage("beta");
        var alpha = _support.CreatePackage(
            "alpha",
            requires: [("beta", "*", false)]);
        var inventory = _support.CreateInventory([alpha, beta]);

        var userRoot = Path.Combine(_support.BaseRoot, "closure-root");
        _support.InstallIntoStore(userRoot, [alpha, beta], inventory);
        var officialAuthority = _support.CreateAuthority(inventory, userRoot);
        using (var revoked = LauncherModuleLoader.Load(
                   userRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   revocationGate: new ModuleRevocationDeniedGate("stale revocation evidence"),
                   officialAddonAuthority: officialAuthority))
        {
            revoked.Modules.Should().BeEmpty();
            revoked.Errors.Should().Contain(error => error.Contains("revocation admission"));
        }

        // Missing dependency target is refused as an unresolved approved closure.
        var missingRoot = Path.Combine(_support.BaseRoot, "missing-dep-root");
        _support.InstallIntoStore(missingRoot, [alpha], inventory);
        var missingAuthority = _support.CreateAuthority(inventory, missingRoot);
        using (var missing = LauncherModuleLoader.Load(
                   missingRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: missingAuthority))
        {
            missing.Modules.Should().BeEmpty();
            missing.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.DependencyMismatch);
        }

        // A different package under the same id cannot substitute for the approved dependency.
        var betaOther = _support.CreatePackage("beta", version: "2.0.0");
        var substitutedRoot = Path.Combine(_support.BaseRoot, "substituted-dep-root");
        _support.InstallIntoStore(substitutedRoot, [alpha], inventory);
        _support.InstallIntoStore(substitutedRoot, [betaOther], inventory: null);
        var substitutedAuthority = _support.CreateAuthority(inventory, substitutedRoot);
        using (var substituted = LauncherModuleLoader.Load(
                   substitutedRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: substitutedAuthority))
        {
            substituted.Modules.Should().BeEmpty();
            substituted.OfficialAddonRefusals.Should().NotBeEmpty();
        }
    }

    [Fact]
    public void LoaderRefusesWrongStoreTreePathAndSymlinkEscape()
    {
        var alpha = _support.CreatePackage("alpha");
        var inventory = _support.CreateInventory([alpha]);
        var entry = inventory.FindEntry("alpha")!;

        var wrongPathRoot = Path.Combine(_support.BaseRoot, "wrong-tree-root");
        var wrongAuthority = _support.CreateAuthority(inventory, wrongPathRoot);
        var wrongTree = new string('a', 64);
        wrongTree.Should().NotBe(entry.TreeDigest);
        var wrongPath = OfficialAddonStore.TreePath(wrongPathRoot, wrongTree, entry.Id);
        OfficialAddonTestSupport.CopyDirectory(alpha, wrongPath);
        var activePath = OfficialAddonStore.ActivePath(wrongPathRoot, entry.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        File.WriteAllBytes(
            activePath,
            OfficialAddonStore.WriteRecordBytes(new OfficialAddonInstallRecord(
                entry.Id,
                entry.Version,
                wrongTree,
                entry.DescriptorDigest,
                entry.PackageDigest,
                entry.Files,
                entry.Bytes,
                inventory.Generation,
                _support.PublisherFingerprint,
                DateTimeOffset.UtcNow)));
        using (var wrongPathLoaded = LauncherModuleLoader.Load(
                   wrongPathRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   now: null,
                   officialAddonAuthority: wrongAuthority))
        {
            wrongPathLoaded.Modules.Should().BeEmpty();
            wrongPathLoaded.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.TreeMismatch);
        }

        var symlinkRoot = Path.Combine(_support.BaseRoot, "symlink-root");
        _support.InstallIntoStore(symlinkRoot, [alpha], inventory);
        var symlinkAuthority = _support.CreateAuthority(inventory, symlinkRoot);
        var treePath = OfficialAddonStore.TreePath(symlinkRoot, entry.TreeDigest, entry.Id);
        var targetPath = Path.Combine(_support.BaseRoot, "symlink-target");
        OfficialAddonTestSupport.CopyDirectory(alpha, targetPath);
        try
        {
            Directory.Delete(treePath, recursive: true);
            Directory.CreateSymbolicLink(treePath, targetPath);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return;
        }
        using (var symlinked = LauncherModuleLoader.Load(
                   symlinkRoot,
                   new ModuleServices(),
                   authority: null,
                   trustPolicy: _support.Policy,
                   officialAddonAuthority: symlinkAuthority))
        {
            symlinked.Modules.Should().BeEmpty();
            symlinked.OfficialAddonRefusals.Should().Contain(refusal =>
                refusal.Reason == OfficialAddonAdmissionReason.OutsideStore);
        }
    }
}
