namespace Re.Modules;

/// <summary>The typed outcome of checking one directory against a loaded protected release
/// inventory. Only <see cref="ReleaseMember"/> grants release authority.</summary>
internal enum ReleaseInventoryStatus
{
    ReleaseMember,
    NotListed,
    Reserved,
    Mismatch,
    OutsideReleaseRoot,
    Invalid,
}

/// <summary>The precise reason paired with <see cref="ReleaseInventoryStatus"/>.</summary>
internal enum ReleaseInventoryReason
{
    None,
    ExactMatch,
    NotListed,
    NonHostRole,
    OutsideReleaseRoot,
    InvalidDirectory,
    InvalidManifest,
    InspectionFailed,
    VersionMismatch,
    AssemblyMismatch,
    EntryMismatch,
    DescriptorMismatch,
    TreeMismatch,
    FilesMismatch,
    BytesMismatch,
    DependencyMismatch,
}

/// <summary>The result of one release-authority directory check. A non-null
/// <see cref="Entry"/> means the module id is reserved by the inventory and may never fall through
/// to another package with the same id.</summary>
internal sealed record ModuleReleaseInventoryMatch(
    ReleaseInventoryStatus Status,
    ReleaseInventoryReason Reason,
    ModuleReleaseInventoryEntry? Entry,
    string? Error)
{
    internal bool IsReleaseMember => Status == ReleaseInventoryStatus.ReleaseMember;
}

/// <summary>Loads exactly one verified protected release inventory and binds it to one release
/// image root. It never generates an inventory and never scans a directory to build authority.
/// Directory checks require both exact inventory contents and physical containment under the
/// verified release root, so copied user paths, symlinks and directory-name, publisher or
/// distribution claims cannot substitute for release origin.</summary>
internal sealed class ModuleReleaseAuthority
{
    private readonly string _releaseRoot;

    private ModuleReleaseAuthority(
        ModuleReleaseInventory inventory,
        string releaseRoot)
    {
        Inventory = inventory;
        _releaseRoot = releaseRoot;
    }

    internal ModuleReleaseInventory Inventory { get; }

    internal string ReleaseRoot => _releaseRoot;

    internal static bool TryLoad(
        string inventoryPath,
        string releaseRoot,
        out ModuleReleaseAuthority? authority,
        out string? error)
    {
        authority = null;
        error = null;
        if (string.IsNullOrWhiteSpace(inventoryPath))
        {
            error = "Release inventory path is missing.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(releaseRoot))
        {
            error = "Release image root is missing.";
            return false;
        }
        if (!ModuleReleaseInventory.TryRead(inventoryPath, out var inventory, out var inventoryError))
        {
            error = inventoryError;
            return false;
        }

        string rootFull;
        try
        {
            rootFull = Path.GetFullPath(releaseRoot);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            error = $"Release image root '{releaseRoot}' is invalid: {exception.Message}";
            return false;
        }
        if (!Directory.Exists(rootFull))
        {
            error = $"Release image root '{rootFull}' does not exist.";
            return false;
        }
        var physicalRoot = ResolvePhysicalPath(rootFull);
        if (physicalRoot is null)
        {
            error = $"Release image root '{rootFull}' could not be resolved.";
            return false;
        }
        authority = new ModuleReleaseAuthority(inventory, physicalRoot);
        return true;
    }

    internal ModuleReleaseInventoryEntry? FindEntry(string id) =>
        Inventory.Entries.FirstOrDefault(entry =>
            string.Equals(entry.Id, id, StringComparison.Ordinal));

    internal bool IsReservedId(string id) => FindEntry(id) is not null;

    internal ModuleReleaseInventoryMatch CheckDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Invalid,
                ReleaseInventoryReason.InvalidDirectory,
                null,
                "Module directory is missing.");
        }
        if (HasParentSegment(directory))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.OutsideReleaseRoot,
                ReleaseInventoryReason.OutsideReleaseRoot,
                null,
                $"Module directory '{directory}' contains a parent path segment.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(directory);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Invalid,
                ReleaseInventoryReason.InvalidDirectory,
                null,
                $"Module directory '{directory}' is invalid: {exception.Message}");
        }
        if (!Directory.Exists(full))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Invalid,
                ReleaseInventoryReason.InvalidDirectory,
                null,
                $"Module directory '{full}' does not exist.");
        }

        var physical = ResolvePhysicalPath(full);
        if (physical is null || !IsStrictlyUnder(_releaseRoot, physical))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.OutsideReleaseRoot,
                ReleaseInventoryReason.OutsideReleaseRoot,
                null,
                $"Module directory '{full}' is outside the verified release image.");
        }

        if (!ModuleManifestReader.TryRead(full, out var manifest, out var manifestError))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Invalid,
                ReleaseInventoryReason.InvalidManifest,
                null,
                manifestError);
        }

        var entry = FindEntry(manifest.Id);
        if (entry is null)
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.NotListed,
                ReleaseInventoryReason.NotListed,
                null,
                null);
        }
        if (!string.Equals(
                entry.Role,
                ModuleReleaseInventoryEntry.HostRole,
                StringComparison.Ordinal))
        {
            return new ModuleReleaseInventoryMatch(
                ReleaseInventoryStatus.Reserved,
                ReleaseInventoryReason.NonHostRole,
                entry,
                $"Module '{entry.Id}' is recorded in the release inventory with role "
                + $"'{entry.Role}', not '{ModuleReleaseInventoryEntry.HostRole}'.");
        }

        var inspection = ModulePackageInspector.InspectDirectory(full, verifyTrust: false);
        if (!inspection.Valid
            || inspection.Descriptor is null
            || inspection.Tree is null
            || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.InspectionFailed,
                inspection.Error ?? "package inspection failed");
        }
        if (!string.Equals(inspection.Descriptor.Id, entry.Id, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.EntryMismatch,
                $"Module id '{inspection.Descriptor.Id}' does not match release entry '{entry.Id}'.");
        }
        if (!string.Equals(inspection.Descriptor.Version, entry.Version, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.VersionMismatch,
                $"Module '{entry.Id}' version '{inspection.Descriptor.Version}' does not match "
                + $"release version '{entry.Version}'.");
        }
        if (!string.Equals(inspection.Descriptor.Assembly, entry.Assembly, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.AssemblyMismatch,
                $"Module '{entry.Id}' assembly '{inspection.Descriptor.Assembly}' does not match "
                + $"release assembly '{entry.Assembly}'.");
        }
        if (!string.Equals(inspection.Descriptor.Entry, entry.Entry, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.EntryMismatch,
                $"Module '{entry.Id}' entry '{inspection.Descriptor.Entry}' does not match "
                + $"release entry '{entry.Entry}'.");
        }
        if (!string.Equals(
                inspection.CanonicalDescriptorDigest,
                entry.DescriptorDigest,
                StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.DescriptorMismatch,
                $"Module '{entry.Id}' canonical descriptor does not match release "
                + $"{Inventory.ReleaseId} ({Inventory.Rid}).");
        }
        if (!string.Equals(inspection.Tree.Digest, entry.TreeDigest, StringComparison.Ordinal))
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.TreeMismatch,
                $"Module '{entry.Id}' file tree does not match release "
                + $"{Inventory.ReleaseId} ({Inventory.Rid}).");
        }
        if (inspection.Tree.Files.Count != entry.Files)
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.FilesMismatch,
                $"Module '{entry.Id}' file count {inspection.Tree.Files.Count} does not match "
                + $"release entry {entry.Files}.");
        }
        if (inspection.Tree.TotalBytes != entry.Bytes)
        {
            return Mismatch(
                entry,
                ReleaseInventoryReason.BytesMismatch,
                $"Module '{entry.Id}' byte count {inspection.Tree.TotalBytes} does not match "
                + $"release entry {entry.Bytes}.");
        }

        var pinnedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pin in entry.Dependencies)
        {
            var separator = pin.IndexOf('@');
            if (separator > 0)
                pinnedIds.Add(pin[..separator]);
        }
        foreach (var requirement in inspection.Dependencies)
        {
            if (pinnedIds.Contains(requirement.Id))
                continue;
            if (requirement.Optional && FindEntry(requirement.Id) is null)
                continue;
            return Mismatch(
                entry,
                ReleaseInventoryReason.DependencyMismatch,
                $"Module '{entry.Id}' dependency '{requirement.Id}' is not bound by the release "
                + "inventory.");
        }

        return new ModuleReleaseInventoryMatch(
            ReleaseInventoryStatus.ReleaseMember,
            ReleaseInventoryReason.ExactMatch,
            entry,
            null);

        static ModuleReleaseInventoryMatch Mismatch(
            ModuleReleaseInventoryEntry entry,
            ReleaseInventoryReason reason,
            string error) =>
            new(
                ReleaseInventoryStatus.Mismatch,
                reason,
                entry,
                error);
    }

    private static bool IsStrictlyUnder(string root, string candidate)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(candidate, root, comparison))
            return false;
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length
            && candidate.StartsWith(prefix, comparison);
    }

    private static bool HasParentSegment(string path)
    {
        foreach (var segment in path.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
                return true;
        }
        return false;
    }

    private static string? ResolvePhysicalPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return null;
            var current = root;
            var segments = full[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(next)
                    ? new DirectoryInfo(next)
                    : new FileInfo(next);
                if (info.LinkTarget is not null)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null)
                        return null;
                    current = Path.GetFullPath(target.FullName);
                }
                else
                {
                    current = next;
                }
            }
            return Path.GetFullPath(current);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return null;
        }
    }
}
