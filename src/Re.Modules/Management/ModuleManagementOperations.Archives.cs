using System.Globalization;
using Re.Abi;
using Re.GameKit;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Vocab.Core;
using Re.Product;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    /// <summary>Zip and tar packages share one confined extractor. The limits map the module
    /// package policy onto <see cref="ArchiveLimits"/>: at most <see cref="MaximumArchiveEntries"/>
    /// entries, and at most <see cref="MaximumArchiveBytes"/> uncompressed in one entry or the
    /// whole archive, which never let a package expand past the old single budget.</summary>
    private static readonly ArchiveLimits ModuleArchiveLimits = new()
    {
        MaxEntries = MaximumArchiveEntries,
        MaxEntryBytes = MaximumArchiveBytes,
        MaxTotalBytes = MaximumArchiveBytes,
        RejectLinks = true,
    };

    internal static void ExtractPackageArchive(string archive, string destination)
    {
        try
        {
            // The extractor detects zip and tar from the file's magic, so a registry cache named
            // after its digest needs no original suffix and no extension-based branch here.
            Archives.Extract(archive, destination, ModuleArchiveLimits);
        }
        catch (Exception exception) when (exception is ArchiveLimitException or PathSafetyException)
        {
            // Archive-content failures (malformed entries, limits, links and traversal) become
            // InvalidDataException for package callers. Destination I/O failures stay
            // IOException/UnauthorizedAccessException; PreparePackageSource catches both kinds.
            throw new InvalidDataException(exception.Message, exception);
        }
    }

    private static void CopyPackage(string source, string destination)
    {
        var sourceAttributes = File.GetAttributes(source);
        if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                $"Package root '{source}' is a symbolic link or junction; module packages must "
                + "carry their own files.");
        }

        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    $"Package entry '{entry}' is a symbolic link or junction; module packages must "
                    + "carry their own files.");
            }

            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
            {
                CopyPackage(entry, target);
            }
            else
            {
                File.Copy(entry, target, overwrite: true);
                if (!OperatingSystem.IsWindows())
                    ApplyUnixMode(target, File.GetUnixFileMode(entry));
            }
        }
    }

    /// <summary>Copies only ordinary rwx permission bits. Tar and zip can carry setuid, setgid
    /// and sticky bits; a module package must never be able to install those.</summary>
    private static void ApplyUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        const UnixFileMode permissions =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var safe = mode & permissions;
        if (safe != 0)
            File.SetUnixFileMode(path, safe);
    }

    /// <summary>Chooses a unique rollback path without moving anything. The delivery transaction
    /// performs the move, so the same path is used by both the live commit and crash recovery.</summary>
    private static string NextBackupPath(string root, string id)
    {
        var directory = Path.Combine(root, BackupDirectoryName, id);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var backup = Path.Combine(directory, stamp);
        var suffix = 1;
        while (PathExists(backup) || File.Exists(backup + ".receipt.json"))
        {
            backup = Path.Combine(directory, $"{stamp}-{suffix.ToString(CultureInfo.InvariantCulture)}");
            suffix++;
        }

        return backup;
    }

    /// <summary>Keeps the newest module trees and their receipt snapshots together.</summary>
    private static void PruneBackups(string root, string id)
    {
        var directory = Path.Combine(root, BackupDirectoryName, id);
        if (!Directory.Exists(directory))
            return;

        var backups = Directory.EnumerateDirectories(directory)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        foreach (var backup in backups.Take(Math.Max(0, backups.Length - MaximumBackups)))
        {
            TryDeletePath(backup);
            TryDeletePath(backup + ".receipt.json");
        }

        var kept = backups
            .TakeLast(MaximumBackups)
            .Select(path => Path.GetFileName(path))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var receipt in Directory.EnumerateFiles(directory, "*.receipt.json"))
        {
            var stem = Path.GetFileName(receipt)[..^".receipt.json".Length];
            if (!kept.Contains(stem))
                TryDeletePath(receipt);
        }
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            else if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover rollback directory is recoverable; it must not fail the operation that
            // already succeeded.
        }
    }

    private static bool PathExists(string path) => Directory.Exists(path) || File.Exists(path);

    /// <summary>Whether <paramref name="path"/> is strictly below <paramref name="root"/>.</summary>
    private static bool IsUnder(string root, string path)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // A failed cleanup must not turn a completed install into a reported failure; the
            // staging name is unique and a later install never reuses it.
        }
    }

    /// <summary>Removes the staging parent once nothing else is using it; a concurrent install's
    /// directory keeps it alive.</summary>
    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // Same reasoning as the staging cleanup: an empty leftover is harmless.
        }
    }
}
