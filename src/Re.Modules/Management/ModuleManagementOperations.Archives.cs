using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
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
    internal static void ExtractPackageArchive(string archive, string destination)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(archive, destination);
            return;
        }

        ExtractTar(archive, destination);
    }

    private static void ExtractZip(string archive, string destination)
    {
        using var package = ZipFile.OpenRead(archive);
        var entries = 0;
        long total = 0;
        foreach (var entry in package.Entries)
        {
            if (++entries > MaximumArchiveEntries)
                throw new InvalidDataException(
                    $"archive has more than {MaximumArchiveEntries} entries.");

            var target = SafeArchivePath(destination, entry.FullName);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            using var input = entry.Open();
            CopyArchiveEntry(input, target, ref total);
            ApplyUnixMode(target, (UnixFileMode)((entry.ExternalAttributes >> 16) & 0xFFF));
        }
    }

    private static void ExtractTar(string archive, string destination)
    {
        using var file = File.OpenRead(archive);
        // Registry downloads are cached under a digest name, so the original suffix is not
        // available here. Detect gzip from its header instead of trusting the file name.
        using var decompressed = HasGzipHeader(file)
            ? new GZipStream(file, CompressionMode.Decompress)
            : null;
        Stream content = decompressed is null ? file : decompressed;
        using var reader = new TarReader(content);
        var entries = 0;
        long total = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (++entries > MaximumArchiveEntries)
                throw new InvalidDataException(
                    $"archive has more than {MaximumArchiveEntries} entries.");

            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes
                or TarEntryType.ExtendedAttributes)
            {
                continue;
            }

            var target = SafeArchivePath(destination, entry.Name);
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile
                or TarEntryType.V7RegularFile
                or TarEntryType.ContiguousFile)
                || entry.DataStream is null)
            {
                throw new InvalidDataException(
                    $"archive entry '{entry.Name}' is not a regular file or directory.");
            }

            CopyArchiveEntry(entry.DataStream, target, ref total);
            ApplyUnixMode(target, entry.Mode);
        }
    }

    private static bool HasGzipHeader(FileStream file)
    {
        Span<byte> header = stackalloc byte[2];
        var read = file.Read(header);
        file.Position = 0;
        return read == 2 && header[0] == 0x1F && header[1] == 0x8B;
    }

    private static string SafeArchivePath(string destination, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            throw new InvalidDataException($"archive contains an invalid path '{name}'.");

        var normalized = name.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException($"archive contains an absolute path '{name}'.");

        var fullDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var target = Path.GetFullPath(Path.Combine(fullDestination, normalized));
        var prefix = fullDestination + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"archive path '{name}' escapes its destination.");
        return target;
    }

    private static void CopyArchiveEntry(Stream input, string target, ref long total)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var output = new FileStream(
            target,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaximumArchiveBytes)
                throw new InvalidDataException(
                    $"archive expands beyond {MaximumArchiveBytes / (1024 * 1024)} MiB.");

            output.Write(buffer, 0, read);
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
