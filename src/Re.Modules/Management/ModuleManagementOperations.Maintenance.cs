using Re.GameKit;
using Re.Product;
using Re.Product.Api;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    internal sealed record RetainedPackage(string Version, string Directory, string? ReceiptPath);

    private static string? LatestBackup(string root, string id)
    {
        var directory = Path.Combine(root, BackupDirectoryName, id);
        return Directory.Exists(directory) ? Directory.EnumerateDirectories(directory).Max(StringComparer.Ordinal) : null;
    }

    internal RetainedPackage? Retained(string id)
    {
        var root = RootPath();
        if (!IsSafeModuleId(id)) return null;
        if (IsOfficialAddonId(id))
        {
            var directory = OfficialAddonStore.BackupDirectory(root, id);
            if (!Directory.Exists(directory) || deployment.OfficialAddons?.FindEntry(id) is not { } entry) return null;
            foreach (var file in Directory.EnumerateFiles(directory, "*.record.json").OrderDescending(StringComparer.Ordinal))
            {
                if (!OfficialAddonStore.TryReadRecord(file, out var record, out _) || record is null
                    || record.Id != id || !MatchesInventory(record, entry)) continue;
                var tree = OfficialAddonStore.TreePath(root, entry.TreeDigest, id);
                return Directory.Exists(tree) ? new(entry.Version, tree, null) : null;
            }
            return null;
        }
        var backup = LatestBackup(root, id);
        if (backup is null || !ModuleManifestReader.TryRead(backup, out var manifest, out _) || manifest.Id != id)
            return null;
        return new(manifest.Version, backup, backup + ".receipt.json");
    }

    private static bool MatchesInventory(OfficialAddonInstallRecord record, OfficialAddonInventoryEntry entry) =>
        record.Version == entry.Version && record.TreeDigest == entry.TreeDigest
        && record.DescriptorDigest == entry.DescriptorDigest && record.PackageDigest == entry.PackageDigest
        && record.Files == entry.Files && record.Bytes == entry.Bytes;

    internal static string ManifestDigest(string path) => AtomicFile.Sha256File(Path.Combine(path, ModuleManifest.FileName));

    internal static IEnumerable<ModuleRequirement> RestoredRequirements(ModuleManifest manifest, string? receiptPath)
    {
        foreach (var requirement in manifest.Requirements()) yield return requirement;
        if (receiptPath is null || ModuleReceiptStore.ReadPath(receiptPath) is not { } receipt) yield break;
        if (receipt.Id != manifest.Id || receipt.Version != manifest.Version || receipt.SchemaVersion != ModuleReceipt.CurrentSchemaVersion)
            throw new InvalidDataException("The retained receipt does not match the rollback package.");
        foreach (var dep in receipt.Dependencies) yield return new ModuleRequirement(dep.Id, dep.Range);
    }

    private string? ValidateRollback(string id, ModuleManifest manifest, string? receipt, ModuleInstallObservation? expected)
    {
        var state = new ModulePackageState(deployment);
        if (expected is not null && (!state.Managed.TryGetValue(id, out var current)
            || current.Version != expected.InstalledVersion))
            return "The installed version changed. Refresh and retry.";
        return state.ValidateChange(id, ModulePackageAction.Rollback, manifest.Version, RestoredRequirements(manifest, receipt));
    }

    internal async Task<ProductCommandResult> ApplyMaintenanceAsync(ModuleInstallRequest request,
        ModuleInstallObservation observation, CancellationToken ct)
    {
        var root = RootPath();
        var id = request.ModuleId;
        ct.ThrowIfCancellationRequested();
        if (request.Action == ModulePackageAction.Rollback)
            return RefreshLock("module.rollback", await RollbackAsync(new ModuleRollbackInput(id), ct, observation).ConfigureAwait(false));

        using var transaction = DeliveryTransaction.Begin(ModuleReceiptStore.TransactionDirectoryFor(root), "module-maintenance");
        var state = new ModulePackageState(deployment);
        if (state.ValidateChange(id, request.Action, request.Version) is { } refusal)
            return ProductCommandResult.Failure(refusal);
        if (ManifestDigest(state.Managed[id].Directory) != observation.PackageSha256)
            return ProductCommandResult.Failure("The installed package changed. Refresh and retry.");
        if (request.Action == ModulePackageAction.Remove)
            return RefreshLock("module.remove", Remove(new ModuleRemoveInput(id, Yes: true)));
        if (request.Action is not (ModulePackageAction.Disable or ModulePackageAction.Enable))
            return ProductCommandResult.Failure("Unknown module action.");
        ModulePackageState.SetDisabled(root, id, request.Action == ModulePackageAction.Disable);
        return new ProductCommandResult(true, []);
    }
}
