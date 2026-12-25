using System.Globalization;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

/// <summary>The content-addressed official add-on install, update, rollback and remove path. A
/// registry install is accepted only when its offer comes from a signed registry and the staged
/// package exactly matches the update-key-approved official add-on inventory entry; verified
/// bytes are promoted under <c>.official/store/&lt;treeDigest&gt;/&lt;id&gt;</c> and an active
/// record is swapped atomically with the receipt. Local directory installs are refused for an
/// official add-on id because they cannot prove provenance.</summary>
internal sealed partial class ModuleManagementOperations
{
    private OfficialAddonInventory? _refreshedOfficialInventory;

    private const string OfficialAddonLocalRefusal =
        "is an approved official add-on id and can only be installed from the signed registry into "
        + "the host-owned content-addressed official add-on store; a local directory or archive "
        + "cannot prove provenance.";

    private async Task<ProductCommandResult> RefreshOfficialAddonsAsync(CancellationToken ct)
    {
        var refresh = services.Find<IOfficialAddonRefresh>();
        if (refresh is null)
        {
            return ProductCommandResult.Failure(
                "Official add-on refresh is not configured in this composition; no snapshot was fetched.");
        }
        OfficialAddonRefreshResult result;
        try
        {
            result = await refresh.RefreshAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException)
        {
            return ProductCommandResult.Failure(
                $"Official add-on refresh failed: {exception.Message}");
        }
        if (!result.Success)
        {
            return ProductCommandResult.Failure(
                result.Error ?? "Official add-on refresh failed without an error detail.");
        }
        if (result.Inventory is { } refreshed)
            _refreshedOfficialInventory = refreshed;
        var fields = new List<ResultField>
        {
            new("Status", "official-addons"),
            new("Updated", result.Updated ? "yes" : "no"),
        };
        if (result.Inventory is { } inventory)
        {
            fields.Add(new ResultField("Channel", inventory.Channel));
            fields.Add(new ResultField(
                "Generation",
                inventory.Generation.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new ResultField("Digest", inventory.Digest));
            if (services.Find<ProductPaths>() is { } paths)
            {
                fields.Add(new ResultField(
                    "Cache",
                    OfficialAddonCachePaths.ForDataRoot(paths.Data, inventory.Channel).SnapshotPath));
            }
        }
        fields.Add(new ResultField("Next", RestartAdvice));
        return new ProductCommandResult(true, fields);
    }

    private bool IsOfficialAddonId(string id) =>
        deployment.OfficialAddons?.IsApprovedId(id) == true
        || _refreshedOfficialInventory?.FindEntry(id) is not null
        || HasOfficialAddonHistory(RootPath(), id);

    internal static bool HasOfficialAddonHistory(string root, string id)
    {
        if (!OfficialAddonInventory.IsIdentifier(id, 128))
            return false;
        try
        {
            if (File.Exists(OfficialAddonStore.ActivePath(root, id))
                || Directory.Exists(OfficialAddonStore.BackupDirectory(root, id)))
            {
                return true;
            }
            var storeRoot = OfficialAddonStore.StoreRoot(root);
            if (!Directory.Exists(storeRoot))
                return false;
            return Directory.EnumerateDirectories(storeRoot)
                .Any(tree => Directory.Exists(Path.Combine(tree, id)));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private string? OfficialAddonLocalInstallRefusal(string id) =>
        IsOfficialAddonId(id)
            ? $"Module '{id}' {OfficialAddonLocalRefusal}"
            : null;

    private async Task<ProductCommandResult> ApplyOfficialAddonRegistryResolutionAsync(
        ModuleRegistryLoader loader,
        ModuleRegistryLoad load,
        ModuleRevocationFeedResult feed,
        ModuleRegistryInstallInput input,
        ModuleRegistryResolution resolution,
        OfficialAddonAuthority authority,
        bool requireSignedPackages,
        CancellationToken ct)
    {
        var registry = load.Registry
            ?? throw new InvalidOperationException("The registry was not loaded.");
        var installed = InstalledVersions();
        var selections = new List<ModuleRegistrySelection>();
        var skipped = new List<string>();
        foreach (var selection in resolution.Packages)
        {
            if (BundledModulePath(selection.Id) is { } bundled)
            {
                return ProductCommandResult.Failure(
                    $"Module '{selection.Id}' is bundled with the launcher at '{bundled}' and the "
                    + $"installed copy does not satisfy '{selection.Id}' {selection.Version}. "
                    + "Install a launcher update instead.");
            }
            if (installed.TryGetValue(selection.Id, out var installedVersion))
            {
                if (string.Equals(installedVersion, selection.Version, StringComparison.Ordinal)
                    && !input.Replace)
                {
                    skipped.Add($"{selection.Id}: already installed at {installedVersion}");
                    continue;
                }
                if (!input.Replace
                    && ModuleVersion.TryParse(installedVersion, out var current, out _)
                    && ModuleVersion.TryParse(selection.Version, out var selected, out _)
                    && selected.CompareTo(current) < 0)
                {
                    return ProductCommandResult.Failure(
                        $"'{selection.Id}' {installedVersion} is installed, but the resolution "
                        + $"selects older {selection.Version}. Re-run with --replace to downgrade.");
                }
            }
            if (authority.FindEntry(selection.Id) is { } approved)
            {
                if (!registry.IsSigned(selection.Entry))
                {
                    return ProductCommandResult.Failure(
                        $"Official add-on '{selection.Id}' registry offer is not from a signed "
                        + "registry; refusing the install.");
                }
                if (!string.Equals(approved.Version, selection.Version, StringComparison.Ordinal))
                {
                    return ProductCommandResult.Failure(
                        $"Official add-on '{selection.Id}' offer version '{selection.Version}' "
                        + $"does not match the approved inventory version '{approved.Version}'.");
                }
            }
            else if (IsOfficialAddonId(selection.Id))
            {
                return ProductCommandResult.Failure(
                    $"Official add-on '{selection.Id}' is not approved by the current verified "
                    + "official add-on inventory; refusing the install or update.");
            }
            selections.Add(selection);
        }

        var packages = new List<ModuleRegistryInstalledView>();
        var trustWarnings = new List<string>();
        if (selections.Count > 0)
        {
            var root = RootPath();
            Directory.CreateDirectory(root);
            var stagingRoot = Path.Combine(
                root,
                StagingDirectoryName,
                Guid.NewGuid().ToString("N"));
            try
            {
                foreach (var selection in selections)
                {
                    var download = await loader.DownloadAsync(registry, selection.Entry, ct)
                        .ConfigureAwait(false);
                    if (download.Path is null)
                        return ProductCommandResult.Failure(download.Error!);
                    var extractionRoot = Path.Combine(
                        Path.GetTempPath(),
                        "rl-registry-install-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var packageDirectory = PreparePackageSource(
                            download.Path,
                            extractionRoot,
                            out var packageError);
                        if (packageDirectory is null)
                            return ProductCommandResult.Failure(packageError!);
                        if (!ModuleManifestReader.TryRead(
                                packageDirectory,
                                out var manifest,
                                out var manifestError))
                        {
                            return ProductCommandResult.Failure(manifestError!);
                        }
                        if (!string.Equals(manifest.Id, selection.Id, StringComparison.Ordinal)
                            || !string.Equals(manifest.Version, selection.Version, StringComparison.Ordinal))
                        {
                            return ProductCommandResult.Failure(
                                $"Registry entry '{selection.Id}' {selection.Version} contains "
                                + $"manifest '{manifest.Id}' {manifest.Version}; refusing the package.");
                        }
                        CopyPackage(packageDirectory, Path.Combine(stagingRoot, selection.Id));
                    }
                    finally
                    {
                        TryDeleteDirectory(extractionRoot);
                    }
                }

                var known = InstalledModuleIds();
                foreach (var selection in selections)
                    known.Add(selection.Id);
                var validationError = ValidatePackage(
                    stagingRoot,
                    selections[^1].Id,
                    known,
                    feed.List);
                if (validationError is not null)
                    return ProductCommandResult.Failure(validationError);

                var audit = ModuleTrustAudit.Inspect(stagingRoot, deployment.TrustPolicy, feed.List);
                if (!audit.Healthy)
                {
                    return ProductCommandResult.Failure(
                        "The staged registry packages changed or failed their post-validation trust "
                        + "audit: " + string.Join("; ", audit.Errors));
                }
                if (requireSignedPackages)
                {
                    foreach (var selection in selections)
                    {
                        if (authority.FindEntry(selection.Id) is not null)
                            continue;
                        var audited = audit.Modules.FirstOrDefault(candidate =>
                            string.Equals(candidate.Id, selection.Id, StringComparison.Ordinal));
                        if (audited is null
                            || audited.Verification != ModuleVerification.Signed)
                        {
                            return ProductCommandResult.Failure(
                                $"Module '{selection.Id}' {selection.Version} is not signed; a signed "
                                + "package signature is required for a typed registry install.");
                        }
                    }
                }
                var signer = ModuleTrustStore.ComputeSigner(deployment.TrustPolicy);
                var resolvedVersions = new Dictionary<string, string>(installed, StringComparer.Ordinal);
                foreach (var selection in selections)
                    resolvedVersions[selection.Id] = selection.Version;
                var now = DateTimeOffset.UtcNow;
                var plans = new List<(string Target, string Staged, string? Backup)>();
                var receipts = new List<(string Staged, string Target, string? Backup)>();
                var backups = new Dictionary<string, string?>(StringComparer.Ordinal);
                var replaced = new Dictionary<string, bool>(StringComparer.Ordinal);
                var treeBackups = new List<string>();
                var officialMatches = new Dictionary<string, (OfficialAddonInventoryEntry Entry, string Signer)>(
                    StringComparer.Ordinal);
                foreach (var selection in selections)
                {
                    var stagedDirectory = Path.Combine(stagingRoot, selection.Id);
                    var receiptTarget = ModuleReceiptStore.PathFor(root, selection.Id);
                    if (authority.FindEntry(selection.Id) is { } entry)
                    {
                        var match = authority.MatchPackage(
                            stagedDirectory,
                            deployment.TrustPolicy,
                            now,
                            feed.List);
                        if (!match.IsAdmitted
                            || match.Entry is null
                            || string.IsNullOrWhiteSpace(match.SignerSha256)
                            || !string.Equals(match.Entry.Id, entry.Id, StringComparison.Ordinal)
                            || !string.Equals(match.Entry.Version, entry.Version, StringComparison.Ordinal))
                        {
                            return ProductCommandResult.Failure(
                                $"Official add-on '{selection.Id}' staged package does not match the "
                                + $"verified official add-on inventory: {match.Error ?? match.Reason.ToString()}.");
                        }
                        officialMatches[selection.Id] = (match.Entry, match.SignerSha256);
                        var treePath = OfficialAddonStore.TreePath(root, entry.TreeDigest, entry.Id);
                        var activePath = OfficialAddonStore.ActivePath(root, selection.Id);
                        var existed = File.Exists(activePath) || Directory.Exists(treePath)
                            || installed.ContainsKey(selection.Id);
                        replaced[selection.Id] = existed;
                        var backupBase = NextOfficialBackupBase(root, selection.Id);
                        var activeBackup = File.Exists(activePath)
                            ? backupBase + ".record.json"
                            : null;
                        var receiptBackup = File.Exists(receiptTarget)
                            ? backupBase + ".receipt.json"
                            : null;
                        backups[selection.Id] = activeBackup;
                        if (Directory.Exists(treePath))
                        {
                            var existing = authority.MatchPackage(
                                treePath,
                                deployment.TrustPolicy,
                                now,
                                feed.List);
                            if (!existing.IsAdmitted
                                || existing.Entry is null
                                || !string.Equals(
                                    existing.Entry.TreeDigest,
                                    entry.TreeDigest,
                                    StringComparison.Ordinal))
                            {
                                var treeBackup = Path.Combine(
                                    OfficialAddonStore.BackupDirectory(root, selection.Id),
                                    "tree-" + Guid.NewGuid().ToString("N"));
                                treeBackups.Add(treeBackup);
                                plans.Add((treePath, stagedDirectory, treeBackup));
                            }
                        }
                        else
                        {
                            plans.Add((treePath, stagedDirectory, null));
                        }
                        var activeRecord = new OfficialAddonInstallRecord(
                            match.Entry.Id,
                            match.Entry.Version,
                            match.Entry.TreeDigest,
                            match.Entry.DescriptorDigest,
                            match.Entry.PackageDigest,
                            match.Entry.Files,
                            match.Entry.Bytes,
                            authority.Inventory.Generation,
                            match.SignerSha256,
                            now);
                        var stagedRecord = Path.Combine(
                            stagingRoot,
                            ".official-active-" + selection.Id + ".json");
                        File.WriteAllBytes(
                            stagedRecord,
                            OfficialAddonStore.WriteRecordBytes(activeRecord));
                        plans.Add((activePath, stagedRecord, activeBackup));
                        var manifestPath = Path.Combine(stagedDirectory, ModuleManifest.FileName);
                        ModuleManifestReader.TryRead(stagedDirectory, out var manifest, out _);
                        var receipt = new ModuleReceipt(
                            ModuleReceipt.CurrentSchemaVersion,
                            selection.Id,
                            selection.Version,
                            entry.PackageDigest,
                            selection.Entry.Origin ?? load.Source,
                            now,
                            BuildOfficialReceiptDependencies(manifest, entry)
                                .Concat(BuildRegistryReceiptDependencies(selection.Entry, resolvedVersions))
                                .DistinctBy(dep => (dep.Id, dep.Range)).ToArray())
                        {
                            Archive = registry.ResolvePackageUrl(selection.Entry),
                            ArchiveSha256 = selection.Entry.Package.Sha256,
                            DescriptorDigest = entry.DescriptorDigest,
                            TreeDigest = entry.TreeDigest,
                            InventoryGeneration = authority.Inventory.Generation,
                            Signer = match.SignerSha256,
                        };
                        receipts.Add((
                            ModuleReceiptStore.Stage(stagingRoot, receipt),
                            receiptTarget,
                            receiptBackup));
                    }
                    else
                    {
                        var target = Path.Combine(root, selection.Id);
                        replaced[selection.Id] = PathExists(target);
                        var backup = NextBackupPath(root, selection.Id);
                        backups[selection.Id] = backup;
                        plans.Add((target, stagedDirectory, backup));
                        var receiptBackup = File.Exists(receiptTarget)
                            ? backup + ".receipt.json"
                            : null;
                        var receipt = new ModuleReceipt(
                            ModuleReceipt.CurrentSchemaVersion,
                            selection.Id,
                            selection.Version,
                            selection.Entry.Package.Sha256,
                            selection.Entry.Origin ?? load.Source,
                            now,
                            BuildRegistryReceiptDependencies(
                                selection.Entry,
                                resolvedVersions))
                        {
                            Archive = registry.ResolvePackageUrl(selection.Entry),
                            ArchiveSha256 = selection.Entry.Package.Sha256,
                        };
                        receipts.Add((
                            ModuleReceiptStore.Stage(stagingRoot, receipt),
                            receiptTarget,
                            receiptBackup));
                    }
                }

                using (var transaction = DeliveryTransaction.Begin(
                           ModuleReceiptStore.TransactionDirectoryFor(root),
                           "module-registry-install"))
                {
                    if (!SameVersions(installed, InstalledVersions()))
                    {
                        return ProductCommandResult.Failure(
                            "The installed module set changed while the registry plan was staged; "
                            + "nothing was installed. Retry the command.");
                    }
                    foreach (var plan in plans)
                        transaction.Plan(plan.Target, plan.Staged, plan.Backup);
                    foreach (var receipt in receipts)
                        transaction.Plan(receipt.Target, receipt.Staged, receipt.Backup);
                    transaction.Commit();
                }

                foreach (var treeBackup in treeBackups)
                    TryDeletePath(treeBackup);
                foreach (var selection in selections)
                {
                    var entry = audit.Modules.FirstOrDefault(candidate =>
                        string.Equals(candidate.Id, selection.Id, StringComparison.Ordinal));
                    if (entry is null)
                        continue;
                    var warning = ModuleTrustStore.Record(
                        root,
                        entry.Id,
                        entry.Version,
                        entry.Sha256,
                        entry.Verification,
                        signer,
                        selection.Entry.Origin ?? load.Source);
                    if (warning is not null)
                        trustWarnings.Add(warning);
                    if (officialMatches.ContainsKey(selection.Id))
                        PruneOfficialAddonBackups(root, selection.Id);
                    else
                        PruneBackups(root, selection.Id);
                }

                foreach (var selection in selections)
                {
                    var path = authority.FindEntry(selection.Id) is { } approved
                        ? OfficialAddonStore.TreePath(root, approved.TreeDigest, approved.Id)
                        : Path.Combine(root, selection.Id);
                    packages.Add(new ModuleRegistryInstalledView(
                        selection.Id,
                        selection.Version,
                        path,
                        replaced[selection.Id],
                        replaced[selection.Id] ? backups[selection.Id] : null));
                }
            }
            finally
            {
                TryDeleteDirectory(stagingRoot);
                TryDeleteEmptyDirectory(Path.Combine(root, StagingDirectoryName));
            }
        }

        var revocation = feed.List is null
            ? feed.State
            : feed.List.Stale ? "stale" : "fresh";
        if (packages.Count == 0)
        {
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Registry", registry.Document.Name),
                    new ResultField("Requested", input.Id),
                    new ResultField("Installed", "none"),
                    .. skipped.Select(note => new ResultField("Skipped", note)),
                    new ResultField("Revocation", revocation),
                    .. feed.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", feed.Warning)],
                    .. load.Warning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("Warning", load.Warning)],
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, [])
                {
                    Skipped = skipped.ToArray(),
                    Revocation = revocation,
                    Warnings = [
                        .. feed.Warning is null ? Array.Empty<string>() : [feed.Warning],
                        .. load.Warning is null ? Array.Empty<string>() : [load.Warning],
                    ],
                });
        }

        return new ProductCommandResult(
            true,
            [
                new ResultField("Registry", registry.Document.Name),
                new ResultField("Requested", input.Id),
                new ResultField("Installed", packages.Count.ToString(CultureInfo.InvariantCulture)),
                .. packages.Select(package => new ResultField(
                    package.Id,
                    package.Version + (package.Replaced ? "  (replaced)" : string.Empty))),
                .. skipped.Select(note => new ResultField("Skipped", note)),
                .. trustWarnings.Select(warning => new ResultField("TrustStore", warning)),
                new ResultField("Freshness", resolution.Stale ? "stale-within-grace" : "fresh"),
                new ResultField("Revocation", revocation),
                .. feed.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", feed.Warning)],
                .. load.Warning is null
                    ? Array.Empty<ResultField>()
                    : [new ResultField("Warning", load.Warning)],
                new ResultField("Next", RestartAdvice),
            ],
            new ModuleRegistryInstallView(input.Id, load.Source, resolution.Stale, packages)
            {
                Skipped = skipped.ToArray(),
                Revocation = revocation,
                Warnings = [
                    .. trustWarnings,
                    .. feed.Warning is null ? Array.Empty<string>() : [feed.Warning],
                    .. load.Warning is null ? Array.Empty<string>() : [load.Warning],
                ],
            });
    }

    private async Task<ProductCommandResult> RollbackOfficialAddonAsync(
        ModuleRollbackInput input,
        OfficialAddonInstallRecord? active,
        CancellationToken ct, ModuleInstallObservation? expected)
    {
        var authority = deployment.OfficialAddons;
        if (authority is null)
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is an official add-on, but the verified official add-on "
                + "inventory is unavailable; rollback refused.");
        }
        var root = RootPath();
        if (active is null)
        {
            return ProductCommandResult.Failure(
                $"Module '{input.Id}' is not installed in the host-owned official add-on store at "
                + $"'{OfficialAddonStore.StoreRoot(root)}'; there is nothing to roll back.");
        }
        var backupDirectory = OfficialAddonStore.BackupDirectory(root, input.Id);
        var candidates = Directory.Exists(backupDirectory)
            ? Directory.EnumerateFiles(backupDirectory, "*.record.json")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray()
            : [];
        if (candidates.Length == 0)
        {
            return ProductCommandResult.Failure(
                $"Official add-on '{input.Id}' has no retained rollback record. "
                + "Update it with --replace first.");
        }
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);
        var approved = authority.FindEntry(input.Id);
        if (approved is null)
        {
            return ProductCommandResult.Failure(
                $"Official add-on '{input.Id}' is not approved by the current verified official "
                + "add-on inventory; rollback refused.");
        }
        string? sourceRecordPath = null;
        OfficialAddonInstallRecord? sourceRecord = null;
        string? mismatchError = null;
        foreach (var candidatePath in candidates.Reverse())
        {
            if (!OfficialAddonStore.TryReadRecord(
                    candidatePath,
                    out var candidateRecord,
                    out var recordError)
                || candidateRecord is null)
            {
                mismatchError = recordError
                    ?? $"Official add-on rollback record '{candidatePath}' is invalid.";
                continue;
            }
            if (!string.Equals(candidateRecord.Id, input.Id, StringComparison.Ordinal))
            {
                mismatchError = $"Official add-on rollback record '{candidatePath}' declares id "
                    + $"'{candidateRecord.Id}', not '{input.Id}'.";
                continue;
            }
            if (!MatchesInventory(candidateRecord, approved))
            {
                mismatchError = $"Official add-on rollback record '{candidatePath}' does not match "
                    + "the current verified inventory entry; rollback refused.";
                continue;
            }
            sourceRecordPath = candidatePath;
            sourceRecord = candidateRecord;
            break;
        }
        if (sourceRecordPath is null || sourceRecord is null)
        {
            return ProductCommandResult.Failure(
                mismatchError
                ?? $"Official add-on '{input.Id}' has no retained rollback record matching the "
                   + "current verified inventory entry.");
        }
        var now = DateTimeOffset.UtcNow;
        var treePath = OfficialAddonStore.TreePath(root, approved.TreeDigest, input.Id);
        if (!Directory.Exists(treePath))
        {
            return ProductCommandResult.Failure(
                $"Official add-on '{input.Id}' content-addressed tree '{treePath}' is missing; "
                + "rollback refused.");
        }
        var match = authority.MatchPackage(treePath, deployment.TrustPolicy, now, feed.List);
        if (!match.IsAdmitted
            || match.Entry is null
            || string.IsNullOrWhiteSpace(match.SignerSha256)
            || !string.Equals(match.Entry.TreeDigest, approved.TreeDigest, StringComparison.Ordinal))
        {
            return ProductCommandResult.Failure(
                $"Official add-on rollback package failed admission: {match.Error ?? match.Reason.ToString()}.");
        }

        var temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            "rl-official-rollback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            var activePath = OfficialAddonStore.ActivePath(root, input.Id);
            var receiptTarget = ModuleReceiptStore.PathFor(root, input.Id);
            var backupBase = NextOfficialBackupBase(root, input.Id);
            var activeBackup = File.Exists(activePath)
                ? backupBase + ".record.json"
                : null;
            var receiptBackup = File.Exists(receiptTarget)
                ? backupBase + ".receipt.json"
                : null;
            var restored = new OfficialAddonInstallRecord(
                match.Entry.Id,
                match.Entry.Version,
                match.Entry.TreeDigest,
                match.Entry.DescriptorDigest,
                match.Entry.PackageDigest,
                match.Entry.Files,
                match.Entry.Bytes,
                authority.Inventory.Generation,
                match.SignerSha256,
                now);
            var stagedRecord = Path.Combine(temporaryRoot, input.Id + ".record.json");
            File.WriteAllBytes(stagedRecord, OfficialAddonStore.WriteRecordBytes(restored));
            ModuleManifestReader.TryRead(treePath, out var manifest, out _);
            if (expected is not null && (manifest.Version != expected.ResolvedVersion
                || ManifestDigest(treePath) != expected.PackageSha256))
                return ProductCommandResult.Failure("The approved rollback package changed since review.");
            var receipt = new ModuleReceipt(
                ModuleReceipt.CurrentSchemaVersion,
                input.Id,
                match.Entry.Version,
                match.Entry.PackageDigest,
                "official-addon-rollback:" + sourceRecordPath,
                now,
                BuildOfficialReceiptDependencies(manifest, match.Entry))
            {
                DescriptorDigest = match.Entry.DescriptorDigest,
                TreeDigest = match.Entry.TreeDigest,
                InventoryGeneration = authority.Inventory.Generation,
                Signer = match.SignerSha256,
            };
            var stagedReceipt = ModuleReceiptStore.Stage(temporaryRoot, receipt);
            using (var transaction = DeliveryTransaction.Begin(
                       ModuleReceiptStore.TransactionDirectoryFor(root),
                       "module-official-rollback"))
            {
                if (ValidateRollback(input.Id, manifest, null, expected) is { } refusal)
                    return ProductCommandResult.Failure(refusal);
                transaction.Plan(activePath, stagedRecord, activeBackup);
                transaction.Plan(receiptTarget, stagedReceipt, receiptBackup);
                transaction.Commit();
            }
            TryDeletePath(sourceRecordPath);
            PruneOfficialAddonBackups(root, input.Id);
            var trustWarning = ModuleTrustStore.Record(
                root,
                match.Entry.Id,
                match.Entry.Version,
                match.Entry.PackageDigest,
                ModuleVerification.Signed,
                ModuleTrustStore.ComputeSigner(deployment.TrustPolicy),
                "official-addon-rollback");
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Module", input.Id),
                    new ResultField("Version", match.Entry.Version),
                    new ResultField("Path", treePath),
                    new ResultField("RestoredFrom", sourceRecordPath),
                    new ResultField("Previous", OfficialAddonStore.TreePath(root, active.TreeDigest, input.Id)),
                    .. trustWarning is null
                        ? Array.Empty<ResultField>()
                        : [new ResultField("TrustStore", trustWarning)],
                    new ResultField("Next", RestartAdvice),
                ],
                new ModuleRollbackView(
                    input.Id,
                    match.Entry.Version,
                    treePath,
                    sourceRecordPath,
                    OfficialAddonStore.TreePath(root, active.TreeDigest, input.Id))
                {
                    Warnings = trustWarning is null ? [] : [trustWarning],
                });
        }
        finally
        {
            TryDeleteDirectory(temporaryRoot);
        }
    }

    private ProductCommandResult RemoveOfficialAddon(
        string root,
        string id,
        OfficialAddonInstallRecord active,
        ModuleRemoveInput input)
    {
        var target = OfficialAddonStore.TreePath(root, active.TreeDigest, id);
        var dependents = ModuleTrustAudit.Dependents(id, deployment.LoadRoots)
            .ToHashSet(StringComparer.Ordinal);
        var installedIds = InstalledVersions().Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var receipt in ModuleReceiptStore.ReadAll(root, out _))
        {
            if (installedIds.Contains(receipt.Id)
                && receipt.Dependencies.Any(dependency =>
                    string.Equals(dependency.Id, id, StringComparison.Ordinal)))
            {
                dependents.Add(receipt.Id);
            }
        }
        if (dependents.Count > 0)
        {
            return ProductCommandResult.Failure(
                $"Refusing to remove module '{id}': it is required by "
                + $"{string.Join(", ", dependents.Select(dependent => $"'{dependent}'"))}. Remove "
                + "those modules first or keep this one installed.");
        }
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                $"Refusing to delete official add-on '{id}' at '{target}' without --yes. "
                + $"Re-run `rl module remove {id} --yes` to confirm.");
        }
        var storeRoot = OfficialAddonStore.StoreRoot(root);
        string[] treeDirectories;
        try
        {
            treeDirectories = Directory.Exists(storeRoot)
                ? Directory.EnumerateDirectories(storeRoot)
                    .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                    .ToArray()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProductCommandResult.Failure(
                $"Official add-on store '{storeRoot}' could not be enumerated for removal: {exception.Message}");
        }
        var treeTargets = treeDirectories
            .Select(treeDirectory => Path.Combine(treeDirectory, id))
            .Where(PathExists)
            .Append(target)
            .Distinct(ModuleReleaseRefusalSummary.PathComparer)
            .ToArray();
        var activePath = OfficialAddonStore.ActivePath(root, id);
        var receiptPath = ModuleReceiptStore.PathFor(root, id);
        RemoveWithTombstone(root, activePath);
        TryDeletePath(receiptPath);
        ModulePackageState.SetDisabled(root, id, false);
        foreach (var treeTarget in treeTargets)
            RemoveWithTombstone(root, treeTarget);
        foreach (var treeDirectory in treeDirectories)
            TryDeleteEmptyDirectory(treeDirectory);
        TryDeleteEmptyDirectory(storeRoot);
        TryDeleteDirectory(OfficialAddonStore.BackupDirectory(root, id));
        TryDeleteEmptyDirectory(OfficialAddonStore.ActiveRoot(root));
        TryDeleteEmptyDirectory(OfficialAddonStore.BackupsRoot(root));
        TryDeleteEmptyDirectory(ModuleReceiptStore.DirectoryFor(root));
        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", id),
                new ResultField("Removed", target),
                new ResultField("Next", RestartAdvice),
            ],
            new ModuleRemoveView(id, target, RestartAdvice));
    }

    private ModuleReceiptDependency[] BuildOfficialReceiptDependencies(
        ModuleManifest manifest,
        OfficialAddonInventoryEntry entry)
    {
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pin in entry.Dependencies)
        {
            if (OfficialAddonInventory.TryParseDependency(
                    pin,
                    out var dependencyId,
                    out var dependencyVersion,
                    out _))
            {
                versions[dependencyId] = dependencyVersion;
            }
        }
        return manifest.Requirements()
            .Where(requirement => versions.ContainsKey(requirement.Id))
            .Select(requirement => new ModuleReceiptDependency(
                requirement.Id,
                requirement.Range ?? "*",
                versions[requirement.Id]))
            .ToArray();
    }

    private static ModuleReceiptDependency[] BuildRegistryReceiptDependencies(
        ModuleRegistryEntry entry,
        IReadOnlyDictionary<string, string> resolvedVersions) =>
        (entry.Dependencies ?? [])
            .Select(dependency => new ModuleReceiptDependency(
                dependency.Id,
                dependency.Range,
                resolvedVersions.TryGetValue(dependency.Id, out var version)
                    ? version
                    : string.Empty))
            .ToArray();

    private static string NextOfficialBackupBase(string root, string id)
    {
        var directory = OfficialAddonStore.BackupDirectory(root, id);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(
            directory,
            stamp + "-" + Guid.NewGuid().ToString("N")[..8]);
        while (File.Exists(candidate + ".record.json")
            || File.Exists(candidate + ".receipt.json"))
        {
            candidate = Path.Combine(
                directory,
                stamp + "-" + Guid.NewGuid().ToString("N")[..8]);
        }
        return candidate;
    }

    private static void PruneOfficialAddonBackups(string root, string id)
    {
        var directory = OfficialAddonStore.BackupDirectory(root, id);
        if (!Directory.Exists(directory))
            return;
        try
        {
            var records = Directory.EnumerateFiles(directory, "*.record.json")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray();
            var keep = records.TakeLast(3).ToHashSet(StringComparer.Ordinal);
            foreach (var record in records)
            {
                if (keep.Contains(record))
                    continue;
                TryDeletePath(record);
                TryDeletePath(record[..^".record.json".Length] + ".receipt.json");
            }
            var keepBases = keep
                .Select(path => path[..^".record.json".Length])
                .ToHashSet(StringComparer.Ordinal);
            foreach (var receipt in Directory.EnumerateFiles(directory, "*.receipt.json"))
            {
                if (!keepBases.Contains(receipt[..^".receipt.json".Length]))
                    TryDeletePath(receipt);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
