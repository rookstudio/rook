using System.Formats.Tar;
using System.IO.Compression;

namespace Re.GameKit;

/// <summary>Bounds every archive reader applies before allocating or writing.</summary>
public sealed record ArchiveLimits
{
    /// <summary>Maximum number of entries.</summary>
    public int MaxEntries { get; init; } = 8192;

    /// <summary>Maximum uncompressed bytes in one entry, measured from the bytes actually read.</summary>
    public long MaxEntryBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Maximum uncompressed bytes across all entries, charged as bytes are actually read.</summary>
    public long MaxTotalBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Reject symbolic and hard links instead of writing them.</summary>
    public bool RejectLinks { get; init; } = true;
}

/// <summary>One validated archive entry, without its bytes.</summary>
public sealed record ArchiveEntryInfo(
    string Path,
    bool IsDirectory,
    long Length,
    int UnixMode);

/// <summary>One validated archive entry with bytes, for small packages that callers map in memory.</summary>
public sealed record ArchiveEntryData(
    string Path,
    bool IsDirectory,
    byte[] Content,
    int UnixMode);

/// <summary>Zip and tar reader with one confinement/limit policy. It never extracts through a
/// symlink and never trusts an entry name; callers choose the destination and optional prefix.</summary>
public static class Archives
{
    /// <summary>Lists entries after validating names, types and limits. No bytes are extracted.</summary>
    public static async Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(
        string archive,
        ArchiveLimits? limits = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        var effective = limits ?? new ArchiveLimits();
        using var source = Open(archive);
        return source.Format == ArchiveFormat.Zip
            ? ListZip(source.Stream, effective, ct)
            : await ListTarAsync(source.Stream, effective, ct).ConfigureAwait(false);
    }

    /// <summary>Reads a ZIP held in memory into validated entries. A convenience for mod packages
    /// that already have the bytes; the same limits and link rules apply.</summary>
    public static IReadOnlyList<ArchiveEntryData> ReadAll(
        byte[] archive,
        ArchiveLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var effective = limits ?? new ArchiveLimits();
        using var stream = new MemoryStream(archive, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var entries = new List<ArchiveEntryData>();
        var budget = new ArchiveBudget(effective);
        foreach (var entry in zip.Entries)
        {
            var path = ValidateZipEntry(entry, effective, entries.Count);
            var directory = entry.Name.Length == 0;
            var length = directory ? 0 : entry.Length;
            var content = directory
                ? []
                : ReadBounded(entry.Open(), length, effective.MaxEntryBytes, budget, entry.FullName);
            entries.Add(new ArchiveEntryData(path, directory, content, Mode(entry)));
        }
        return entries;
    }

    /// <summary>Reads a small archive into validated entries. Use this for manifest-sized files;
    /// large game packages should be streamed with <see cref="ExtractAsync"/>.</summary>
    public static async Task<IReadOnlyList<ArchiveEntryData>> ReadAllAsync(
        string archive,
        ArchiveLimits? limits = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        var effective = limits ?? new ArchiveLimits();
        using var source = Open(archive);
        var entries = new List<ArchiveEntryData>();
        var budget = new ArchiveBudget(effective);
        if (source.Format == ArchiveFormat.Zip)
        {
            using var zip = new ZipArchive(source.Stream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var path = ValidateZipEntry(entry, effective, entries.Count);
                var directory = entry.Name.Length == 0;
                var length = directory ? 0 : entry.Length;
                var content = directory
                    ? []
                    : await ReadBoundedAsync(
                        entry.Open(), length, effective.MaxEntryBytes, budget, entry.FullName, ct)
                        .ConfigureAwait(false);
                entries.Add(new ArchiveEntryData(path, directory, content, Mode(entry)));
            }
            return entries;
        }

        await using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (!TryTarEntry(entry, effective, entries.Count, out var path, out var directory))
                continue;
            var length = directory ? 0 : entry.Length;
            var data = entry.DataStream;
            byte[] content;
            if (directory || data is null)
            {
                if (!directory && length != 0)
                    throw new ArchiveLimitException($"Archive entry '{path}' has no data.");
                content = [];
            }
            else
            {
                content = await ReadBoundedAsync(
                    data, length, effective.MaxEntryBytes, budget, path, ct)
                    .ConfigureAwait(false);
            }
            entries.Add(new ArchiveEntryData(path, directory, content, Mode(entry)));
        }
        return entries;
    }

    /// <summary>Synchronous counterpart for a caller whose public surface is synchronous. It
    /// applies the same limits and confinement as <see cref="ExtractAsync"/>.</summary>
    public static void Extract(
        string archive,
        string destination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var effective = limits ?? new ArchiveLimits();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        Directory.CreateDirectory(root);
        var prefix = string.IsNullOrWhiteSpace(stripPrefix)
            ? null
            : PathSafety.Relative(stripPrefix);
        using var source = Open(archive);
        var budget = new ArchiveBudget(effective);
        var count = 0;
        if (source.Format == ArchiveFormat.Zip)
        {
            using var zip = new ZipArchive(source.Stream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = ValidateZipEntry(entry, effective, count);
                if (!ApplyPrefix(name, prefix, out var relative))
                    continue;
                count++;
                var isDirectory = entry.Name.Length == 0;
                var length = isDirectory ? 0 : entry.Length;
                var target = PathSafety.CombineWithin(root, relative);
                if (isDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                EnsureParents(root, target);
                WriteEntry(entry.Open(), target, length, effective.MaxEntryBytes, budget, name, Mode(entry));
            }
            return;
        }

        using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (tar.GetNextEntry() is { } entry)
        {
            if (!TryTarEntry(entry, effective, count, out var name, out var isDirectory))
                continue;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            count++;
            var length = isDirectory ? 0 : entry.Length;
            var target = PathSafety.CombineWithin(root, relative);
            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            EnsureParents(root, target);
            if (entry.DataStream is null)
                throw new ArchiveLimitException($"Archive entry '{name}' has no data.");
            WriteEntry(entry.DataStream, target, length, effective.MaxEntryBytes, budget, name, Mode(entry));
        }
    }

    /// <summary>Extracts zip or tar entries below a fresh destination. Names are normalized,
    /// traversal and links are rejected, per-entry and total limits are enforced, and an optional
    /// prefix is removed (entries outside it are skipped).</summary>
    public static async Task ExtractAsync(
        string archive,
        string destination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var effective = limits ?? new ArchiveLimits();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        Directory.CreateDirectory(root);
        var prefix = string.IsNullOrWhiteSpace(stripPrefix)
            ? null
            : PathSafety.Relative(stripPrefix);
        using var source = Open(archive);
        var budget = new ArchiveBudget(effective);
        var count = 0;
        if (source.Format == ArchiveFormat.Zip)
        {
            using var zip = new ZipArchive(source.Stream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = ValidateZipEntry(entry, effective, count);
                if (!ApplyPrefix(name, prefix, out var relative))
                    continue;
                count++;
                var isDirectory = entry.Name.Length == 0;
                var length = isDirectory ? 0 : entry.Length;
                var target = PathSafety.CombineWithin(root, relative);
                if (isDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                EnsureParents(root, target);
                WriteEntry(entry.Open(), target, length, effective.MaxEntryBytes, budget, name, Mode(entry));
            }
            return;
        }

        await using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (!TryTarEntry(entry, effective, count, out var name, out var isDirectory))
                continue;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            count++;
            var length = isDirectory ? 0 : entry.Length;
            var target = PathSafety.CombineWithin(root, relative);
            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            EnsureParents(root, target);
            await WriteEntryAsync(
                entry.DataStream,
                target,
                length,
                effective.MaxEntryBytes,
                budget,
                name,
                Mode(entry),
                ct).ConfigureAwait(false);
        }
    }

    private static ArchiveSource Open(string archive)
    {
        var stream = File.OpenRead(archive);
        try
        {
            Span<byte> magic = stackalloc byte[4];
            var read = stream.Read(magic);
            stream.Position = 0;
            if (read >= 2 && magic[0] == 0x50 && magic[1] == 0x4B)
                return new ArchiveSource(stream, ArchiveFormat.Zip);
            if (read >= 2 && magic[0] == 0x1F && magic[1] == 0x8B)
                return new ArchiveSource(
                    new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false),
                    ArchiveFormat.Tar);
            return new ArchiveSource(stream, ArchiveFormat.Tar);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<ArchiveEntryInfo> ListZip(
        Stream stream,
        ArchiveLimits limits,
        CancellationToken ct)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new List<ArchiveEntryInfo>();
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = ValidateZipEntry(entry, limits, entries.Count);
            var directory = entry.Name.Length == 0;
            var length = directory ? 0 : entry.Length;
            total = AddBytes(total, length, limits);
            entries.Add(new ArchiveEntryInfo(path, directory, length, Mode(entry)));
        }
        return entries;
    }

    private static async Task<IReadOnlyList<ArchiveEntryInfo>> ListTarAsync(
        Stream stream,
        ArchiveLimits limits,
        CancellationToken ct)
    {
        var entries = new List<ArchiveEntryInfo>();
        long total = 0;
        await using var tar = new TarReader(stream, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (!TryTarEntry(entry, limits, entries.Count, out var path, out var directory))
                continue;
            var length = directory ? 0 : entry.Length;
            total = AddBytes(total, length, limits);
            entries.Add(new ArchiveEntryInfo(path, directory, length, Mode(entry)));
        }
        return entries;
    }

    private static string ValidateZipEntry(
        ZipArchiveEntry entry,
        ArchiveLimits limits,
        int count)
    {
        if (count >= limits.MaxEntries)
            throw new ArchiveLimitException($"The archive has more than {limits.MaxEntries} entries.");
        var mode = Mode(entry);
        if (limits.RejectLinks && (mode & 0xF000) == 0xA000)
            throw new ArchiveLimitException($"Archive entry '{entry.FullName}' is a symbolic link.");
        if (!PathSafety.TryRelative(entry.FullName, out var path))
            throw new PathSafetyException($"Archive entry '{entry.FullName}' escapes the destination.");
        return path;
    }

    private static bool TryTarEntry(
        TarEntry entry,
        ArchiveLimits limits,
        int count,
        out string path,
        out bool directory)
    {
        path = string.Empty;
        directory = false;
        if (entry.EntryType is TarEntryType.GlobalExtendedAttributes
            or TarEntryType.ExtendedAttributes)
            return false;
        if (count >= limits.MaxEntries)
            throw new ArchiveLimitException($"The archive has more than {limits.MaxEntries} entries.");
        if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
        {
            if (limits.RejectLinks)
                throw new ArchiveLimitException($"Archive entry '{entry.Name}' is a link.");
            return false;
        }
        if (entry.EntryType is not (TarEntryType.RegularFile
            or TarEntryType.ContiguousFile
            or TarEntryType.Directory))
        {
            throw new ArchiveLimitException(
                $"Archive entry '{entry.Name}' has unsupported type {entry.EntryType}.");
        }
        if (!PathSafety.TryRelative(entry.Name, out path))
            throw new PathSafetyException($"Archive entry '{entry.Name}' escapes the destination.");
        directory = entry.EntryType == TarEntryType.Directory;
        return true;
    }

    private static bool ApplyPrefix(string path, string? prefix, out string relative)
    {
        relative = path;
        if (prefix is null)
            return true;
        if (string.Equals(path, prefix, StringComparison.Ordinal))
            return false;
        var marker = prefix + "/";
        if (!path.StartsWith(marker, StringComparison.Ordinal))
            return false;
        relative = path[marker.Length..];
        return relative.Length > 0;
    }

    private static long AddBytes(long total, long length, ArchiveLimits limits)
    {
        if (length < 0 || length > limits.MaxEntryBytes)
            throw new ArchiveLimitException("Archive entry is larger than the configured limit.");
        total += length;
        if (total > limits.MaxTotalBytes)
            throw new ArchiveLimitException("Archive is larger than the configured total limit.");
        return total;
    }

    private static void WriteEntry(
        Stream input,
        string target,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName,
        int mode)
    {
        using (input)
        using (var output = CreateTarget(target))
        {
            _ = CopyBounded(input, output, declaredLength, entryLimit, budget, entryName);
        }
        ApplyMode(target, mode);
    }

    private static async Task WriteEntryAsync(
        Stream? input,
        string target,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName,
        int mode,
        CancellationToken ct)
    {
        if (input is null)
            throw new ArchiveLimitException($"Archive entry '{entryName}' has no data.");
        await using (input.ConfigureAwait(false))
        await using (var output = CreateTarget(target))
        {
            _ = await CopyBoundedAsync(
                input, output, declaredLength, entryLimit, budget, entryName, ct)
                .ConfigureAwait(false);
        }
        ApplyMode(target, mode);
    }

    private static FileStream CreateTarget(string target)
    {
        if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new PathSafetyException($"Archive target '{target}' is a symbolic link.");
        var parent = Path.GetDirectoryName(target)!;
        if (new DirectoryInfo(parent).LinkTarget is not null)
            throw new PathSafetyException($"Archive parent '{parent}' is a symbolic link.");
        Directory.CreateDirectory(parent);
        return new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
    }

    private static void EnsureParents(string root, string target)
    {
        var parent = Path.GetDirectoryName(target);
        while (parent is not null && PathSafety.IsWithin(root, parent)
            && !string.Equals(parent, root, PathComparison))
        {
            // A dangling link is exactly the case Directory.Exists reports false for. Inspect the
            // link itself, so creating a child cannot resolve through it.
            if (new DirectoryInfo(parent).LinkTarget is not null
                || (Directory.Exists(parent)
                    && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0))
            {
                throw new PathSafetyException($"Archive parent '{parent}' is a symbolic link.");
            }
            parent = Path.GetDirectoryName(parent);
        }
    }

    private static byte[] ReadBounded(
        Stream input,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName)
    {
        using (input)
        using (var output = new MemoryStream())
        {
            CopyBounded(input, output, declaredLength, entryLimit, budget, entryName);
            return output.ToArray();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Stream input,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName,
        CancellationToken ct)
    {
        await using (input.ConfigureAwait(false))
        using (var output = new MemoryStream())
        {
            await CopyBoundedAsync(
                input, output, declaredLength, entryLimit, budget, entryName, ct)
                .ConfigureAwait(false);
            return output.ToArray();
        }
    }

    private static long CopyBounded(
        Stream input,
        Stream output,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName)
    {
        if (declaredLength < 0 || declaredLength > entryLimit)
            throw EntryTooLarge(entryName);
        var buffer = new byte[81920];
        long copied = 0;
        while (copied < declaredLength)
        {
            var remainingTotal = budget.Remaining;
            if (remainingTotal <= 0)
                throw TotalTooLarge();
            var want = (int)Math.Min(buffer.Length, Math.Min(declaredLength - copied, remainingTotal));
            var read = input.Read(buffer, 0, want);
            if (read <= 0)
                throw Truncated(entryName);
            budget.Charge(read);
            output.Write(buffer, 0, read);
            copied += read;
        }
        if (input.ReadByte() >= 0)
            throw ExpandedBeyondDeclared(entryName);
        return copied;
    }

    private static async Task<long> CopyBoundedAsync(
        Stream input,
        Stream output,
        long declaredLength,
        long entryLimit,
        ArchiveBudget budget,
        string entryName,
        CancellationToken ct)
    {
        if (declaredLength < 0 || declaredLength > entryLimit)
            throw EntryTooLarge(entryName);
        var buffer = new byte[81920];
        long copied = 0;
        while (copied < declaredLength)
        {
            ct.ThrowIfCancellationRequested();
            var remainingTotal = budget.Remaining;
            if (remainingTotal <= 0)
                throw TotalTooLarge();
            var want = (int)Math.Min(buffer.Length, Math.Min(declaredLength - copied, remainingTotal));
            var read = await input.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
            if (read <= 0)
                throw Truncated(entryName);
            budget.Charge(read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            copied += read;
        }
        if (await input.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false) > 0)
            throw ExpandedBeyondDeclared(entryName);
        return copied;
    }

    private static ArchiveLimitException EntryTooLarge(string entryName) =>
        new($"Archive entry '{entryName}' is larger than the configured limit.");

    private static ArchiveLimitException TotalTooLarge() =>
        new("Archive is larger than the configured total limit.");

    private static ArchiveLimitException Truncated(string entryName) =>
        new($"Archive entry '{entryName}' ended before its declared length.");

    private static ArchiveLimitException ExpandedBeyondDeclared(string entryName) =>
        new($"Archive entry '{entryName}' expanded beyond its declared length.");

    private static int Mode(ZipArchiveEntry entry) => (entry.ExternalAttributes >> 16) & 0xFFFF;

    private static int Mode(TarEntry entry) => (int)entry.Mode;

    private static void ApplyMode(string path, int mode)
    {
        if (OperatingSystem.IsWindows() || mode == 0)
            return;
        try
        {
            File.SetUnixFileMode(path, (UnixFileMode)(mode & 0x1FF));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Mode restoration is best effort on filesystems that cannot represent it.
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>Shared per-archive byte budget. It is charged with bytes actually copied, so an
    /// entry cannot borrow against a declared length it does not honour.</summary>
    private sealed class ArchiveBudget(ArchiveLimits limits)
    {
        private long _total;

        public long Remaining => limits.MaxTotalBytes - _total;

        public void Charge(long bytes)
        {
            if (bytes <= 0)
                return;
            if (bytes > Remaining)
                throw TotalTooLarge();
            _total += bytes;
        }
    }

    private enum ArchiveFormat
    {
        Zip,
        Tar,
    }

    private sealed record ArchiveSource(Stream Stream, ArchiveFormat Format) : IDisposable
    {
        public void Dispose() => Stream.Dispose();
    }
}

/// <summary>A limit or unsupported entry type was found in an archive.</summary>
public sealed class ArchiveLimitException(string message) : Exception(message);
