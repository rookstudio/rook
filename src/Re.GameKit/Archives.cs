using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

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

    /// <summary>Accept tar symbolic links whose targets resolve below the extraction root. Only
    /// applied when <see cref="RejectLinks"/> is false. Zip symbolic links are never published as
    /// links.</summary>
    public bool AllowRelativeLinks { get; init; }
}

/// <summary>An archive whose container format this reader does not implement. It is thrown
/// before any entry is parsed, so a caller can refuse the download or ask for a supported
/// replacement without extracting untrusted bytes as if they were tar.</summary>
public sealed class ArchiveUnsupportedException(string format, string message) : Exception(message)
{
    /// <summary>Stable machine code for admission and CLI diagnostics.</summary>
    public string Code => "archive.unsupported-format";

    /// <summary>The detected container name, for example <c>rar</c>.</summary>
    public string Format { get; } = format;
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

/// <summary>Zip, tar and 7z reader with one confinement/limit policy. 7z decompression is provided
/// by SharpCompress (MIT); the reader still owns entry-name validation, link refusal, limits and
/// destination confinement. It never extracts through a symlink and never trusts an entry name;
/// callers choose the destination and optional prefix.</summary>
public static class Archives
{
    private static readonly byte[] EndOfCentralDirectorySignature = [0x50, 0x4B, 0x05, 0x06];

    /// <summary>Lists entries after validating names, types and limits. No bytes are extracted.</summary>
    public static async Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(
        string archive,
        ArchiveLimits? limits = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        var effective = limits ?? new ArchiveLimits();
        using var source = Open(archive);
        return source.Format switch
        {
            ArchiveFormat.Zip => ListZip(source.Stream, effective, ct),
            ArchiveFormat.SevenZip => ListSevenZip(source.Stream, effective, ct),
            _ => await ListTarAsync(source.Stream, effective, ct).ConfigureAwait(false),
        };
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
    /// large game packages should be streamed with <c>ExtractAsync</c>.</summary>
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

        if (source.Format == ArchiveFormat.SevenZip)
        {
            await using var sevenZip = await ArchiveFactory.OpenAsyncArchive(source.Stream);
            await using var reader = await sevenZip.ExtractAllEntriesAsync();
            while (await reader.MoveToNextEntryAsync(ct).ConfigureAwait(false))
            {
                var entry = reader.Entry;
                if (!TrySevenZipEntry(
                        entry, effective, entries.Count, out var path, out var directory, out _))
                    continue;
                var length = directory ? 0 : entry.Size;
                byte[] content;
                if (directory)
                {
                    content = [];
                }
                else
                {
                    await using var data = await reader.OpenEntryStreamAsync(ct)
                        .ConfigureAwait(false);
                    content = await ReadBoundedAsync(
                            data, length, effective.MaxEntryBytes, budget, path, ct)
                        .ConfigureAwait(false);
                }
                entries.Add(new ArchiveEntryData(
                    path, directory, content, entry.Attrib ?? 0));
            }
            return entries;
        }

        await using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (!TryTarEntry(
                    entry, effective, entries.Count, out var path, out var directory, out _))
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
    /// applies the same limits and confinement as <c>ExtractAsync</c>.</summary>
    public static void Extract(
        string archive,
        string destination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default) =>
        ExtractCore(archive, destination, ".", limits, stripPrefix, ct);

    /// <summary>Synchronous extraction below a trusted root. <paramref name="relativeDestination"/>
    /// is normalized as a path below <paramref name="root"/> and is never treated as a root itself;
    /// entry names are joined beneath it and validated by one <see cref="ConfinedFileSet"/>.
    /// <c>"."</c> extracts directly under the root.</summary>
    public static void Extract(
        string archive,
        string root,
        string relativeDestination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default) =>
        ExtractCore(archive, root, relativeDestination, limits, stripPrefix, ct);

    private static void ExtractCore(
        string archive,
        string root,
        string relativeDestination,
        ArchiveLimits? limits,
        string? stripPrefix,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var effective = limits ?? new ArchiveLimits();
        var destination = NormalizeDestination(relativeDestination);
        var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Directory.CreateDirectory(rootPath);
        var prefix = string.IsNullOrWhiteSpace(stripPrefix)
            ? null
            : PathSafety.Relative(stripPrefix);
        using var set = new ConfinedFileSet(rootPath);
        using var source = Open(archive);
        if (source.Format == ArchiveFormat.SevenZip)
        {
            ExtractSevenZip(
                source.Stream, rootPath, destination, prefix, effective, set, ct);
            return;
        }
        var budget = new ArchiveBudget(effective);
        var count = 0;
        var targets = new HashSet<string>(ArchivePathComparison);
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
                TrackTarget(targets, relative, name);
                var target = Below(destination, relative);
                if (entry.Name.Length == 0)
                {
                    RefuseLinkedEntry(rootPath, target, directory: true);
                    set.CreateDirectory(target);
                    continue;
                }
                RefuseLinkedEntry(rootPath, target, directory: false);
                var length = entry.Length;
                EnsureDeclaredFits(length, effective.MaxEntryBytes, name);
                using var input = entry.Open();
                using var bounded = new BoundedEntryStream(input, length, budget, name);
                set.Write(target, bounded, EntryMode(Mode(entry)));
            }
            set.Commit();
            return;
        }

        using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (tar.GetNextEntry() is { } entry)
        {
            if (!TryTarEntry(
                    entry, effective, count, out var name, out var isDirectory, out var linkTarget))
                continue;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            count++;
            TrackTarget(targets, relative, name);
            var target = Below(destination, relative);
            if (linkTarget is not null)
            {
                RefuseLinkedEntry(rootPath, target, directory: false);
                set.CreateSymbolicLink(target, linkTarget);
                continue;
            }
            if (isDirectory)
            {
                RefuseLinkedEntry(rootPath, target, directory: true);
                set.CreateDirectory(target);
                continue;
            }
            RefuseLinkedEntry(rootPath, target, directory: false);
            var length = entry.Length;
            EnsureDeclaredFits(length, effective.MaxEntryBytes, name);
            var input = entry.DataStream;
            if (input is null)
            {
                if (length != 0)
                    throw new ArchiveLimitException($"Archive entry '{name}' has no data.");
                set.Write(target, ReadOnlySpan<byte>.Empty, EntryMode(Mode(entry)));
                continue;
            }
            using var bounded = new BoundedEntryStream(input, length, budget, name);
            set.Write(target, bounded, EntryMode(Mode(entry)));
        }
        set.Commit();
    }

    /// <summary>Extracts zip or tar entries below a fresh destination. Names are normalized,
    /// traversal and links are rejected, duplicate targets are rejected, per-entry and total
    /// limits are enforced, and an optional prefix is removed (entries outside it are skipped).
    /// Nothing appears at a target before every entry passed validation.</summary>
    public static Task ExtractAsync(
        string archive,
        string destination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default) =>
        ExtractCoreAsync(archive, destination, ".", limits, stripPrefix, ct);

    /// <summary>Extracts below a trusted root and a caller-relative destination.
    /// <paramref name="relativeDestination"/> is normalized as a path below
    /// <paramref name="root"/> and is never treated as a root itself; entry names are joined
    /// beneath it and validated by one <see cref="ConfinedFileSet"/>. <c>"."</c> extracts
    /// directly under the root.</summary>
    public static Task ExtractAsync(
        string archive,
        string root,
        string relativeDestination,
        ArchiveLimits? limits = null,
        string? stripPrefix = null,
        CancellationToken ct = default) =>
        ExtractCoreAsync(archive, root, relativeDestination, limits, stripPrefix, ct);

    private static async Task ExtractCoreAsync(
        string archive,
        string root,
        string relativeDestination,
        ArchiveLimits? limits,
        string? stripPrefix,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var effective = limits ?? new ArchiveLimits();
        var destination = NormalizeDestination(relativeDestination);
        var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Directory.CreateDirectory(rootPath);
        var prefix = string.IsNullOrWhiteSpace(stripPrefix)
            ? null
            : PathSafety.Relative(stripPrefix);
        using var set = new ConfinedFileSet(rootPath);
        using var source = Open(archive);
        if (source.Format == ArchiveFormat.SevenZip)
        {
            await ExtractSevenZipAsync(
                    source.Stream, rootPath, destination, prefix, effective, set, ct)
                .ConfigureAwait(false);
            return;
        }
        var budget = new ArchiveBudget(effective);
        var count = 0;
        var targets = new HashSet<string>(ArchivePathComparison);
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
                TrackTarget(targets, relative, name);
                var target = Below(destination, relative);
                if (entry.Name.Length == 0)
                {
                    RefuseLinkedEntry(rootPath, target, directory: true);
                    set.CreateDirectory(target);
                    continue;
                }
                RefuseLinkedEntry(rootPath, target, directory: false);
                var length = entry.Length;
                EnsureDeclaredFits(length, effective.MaxEntryBytes, name);
                var input = entry.Open();
                await using var bounded = new BoundedEntryStream(input, length, budget, name);
                await set.WriteAsync(target, bounded, EntryMode(Mode(entry)), ct)
                    .ConfigureAwait(false);
            }
            await set.CommitAsync(ct).ConfigureAwait(false);
            return;
        }

        await using var tar = new TarReader(source.Stream, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (!TryTarEntry(
                    entry, effective, count, out var name, out var isDirectory, out var linkTarget))
                continue;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            count++;
            TrackTarget(targets, relative, name);
            var target = Below(destination, relative);
            if (linkTarget is not null)
            {
                RefuseLinkedEntry(rootPath, target, directory: false);
                set.CreateSymbolicLink(target, linkTarget);
                continue;
            }
            if (isDirectory)
            {
                RefuseLinkedEntry(rootPath, target, directory: true);
                set.CreateDirectory(target);
                continue;
            }
            RefuseLinkedEntry(rootPath, target, directory: false);
            var length = entry.Length;
            EnsureDeclaredFits(length, effective.MaxEntryBytes, name);
            var input = entry.DataStream;
            if (input is null)
            {
                if (length != 0)
                    throw new ArchiveLimitException($"Archive entry '{name}' has no data.");
                await set.WriteAsync(target, Stream.Null, EntryMode(Mode(entry)), ct)
                    .ConfigureAwait(false);
                continue;
            }
            await using var bounded = new BoundedEntryStream(input, length, budget, name);
            await set.WriteAsync(target, bounded, EntryMode(Mode(entry)), ct)
                .ConfigureAwait(false);
        }
        await set.CommitAsync(ct).ConfigureAwait(false);
    }

    private static ArchiveSource Open(string archive)
    {
        var stream = RegularFile.OpenRead(archive);
        try
        {
            Span<byte> magic = stackalloc byte[8];
            var read = stream.Read(magic);
            var header = magic[..read];
            if (read >= 2 && header[0] == 0x1F && header[1] == 0x8B)
            {
                stream.Position = 0;
                return new ArchiveSource(
                    new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false),
                    ArchiveFormat.Tar);
            }
            if (Is7zHeader(header))
            {
                stream.Position = 0;
                return new ArchiveSource(stream, ArchiveFormat.SevenZip);
            }
            if (IsRarHeader(header))
            {
                throw new ArchiveUnsupportedException(
                    "rar",
                    "The archive is RAR, which this reader does not support. "
                    + "Publish a zip, tar, tar.gz or tar.xz archive instead.");
            }
            if (IsZipHeader(header)
                || (StartsWithPk(header) && HasEndOfCentralDirectory(stream)))
            {
                stream.Position = 0;
                return new ArchiveSource(stream, ArchiveFormat.Zip);
            }
            stream.Position = 0;
            return new ArchiveSource(stream, ArchiveFormat.Tar);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool Is7zHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 6
        && header[0] == 0x37
        && header[1] == 0x7A
        && header[2] == 0xBC
        && header[3] == 0xAF
        && header[4] == 0x27
        && header[5] == 0x1C;

    private static bool IsRarHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 7
        && header[0] == 0x52
        && header[1] == 0x61
        && header[2] == 0x72
        && header[3] == 0x21
        && header[4] == 0x1A
        && header[5] == 0x07;

    private static bool IsZipHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 4
        && header[0] == 0x50
        && header[1] == 0x4B
        && ((header[2] == 0x03 && header[3] == 0x04)
            || (header[2] == 0x05 && header[3] == 0x06)
            || (header[2] == 0x07 && header[3] == 0x08)
            || (header[2] == 0x01 && header[3] == 0x02));

    private static bool StartsWithPk(ReadOnlySpan<byte> header) =>
        header.Length >= 2 && header[0] == 0x50 && header[1] == 0x4B;

    private static bool HasEndOfCentralDirectory(Stream stream)
    {
        if (!stream.CanSeek)
            return false;
        var position = stream.Position;
        try
        {
            var length = stream.Length;
            if (length < 22)
                return false;
            // The comment field is at most 65,535 bytes, so the record starts at most
            // 22 + 65,535 bytes before EOF.
            var window = (int)Math.Min(length, 22L + 65_535);
            var start = length - window;
            var buffer = new byte[window];
            stream.Position = start;
            var read = 0;
            while (read < window)
            {
                var count = stream.Read(buffer, read, window - read);
                if (count <= 0)
                    break;
                read += count;
            }

            var span = buffer.AsSpan(0, read);
            for (var index = span.Length - 22; index >= 0; index--)
            {
                if (!span.Slice(index, 4).SequenceEqual(EndOfCentralDirectorySignature))
                    continue;
                var candidate = span[index..];
                var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(candidate[20..]);
                if (commentLength != candidate.Length - 22)
                    continue;
                var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(candidate[12..]);
                var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(candidate[16..]);
                if ((long)directoryOffset + directorySize <= length)
                    return true;
            }
            return false;
        }
        finally
        {
            stream.Position = position;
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
            if (!TryTarEntry(
                    entry, limits, entries.Count, out var path, out var directory, out _))
                continue;
            var length = directory ? 0 : entry.Length;
            total = AddBytes(total, length, limits);
            entries.Add(new ArchiveEntryInfo(path, directory, length, Mode(entry)));
        }
        return entries;
    }

    private static IReadOnlyList<ArchiveEntryInfo> ListSevenZip(
        Stream stream,
        ArchiveLimits limits,
        CancellationToken ct)
    {
        using var archive = ArchiveFactory.OpenArchive(stream);
        var entries = new List<ArchiveEntryInfo>();
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!TrySevenZipEntry(
                    entry, limits, entries.Count, out var path, out var directory, out _))
                continue;
            var length = directory ? 0 : entry.Size;
            total = AddBytes(total, length, limits);
            entries.Add(new ArchiveEntryInfo(
                path, directory, length, SevenZipMode(entry)));
        }
        return entries;
    }

    private static int SevenZipMode(IEntry entry) =>
        ((entry.Attrib ?? 0) & 0xF000) is 0x1000 or 0x4000 or 0x8000 or 0xA000 or 0xC000
            ? entry.Attrib!.Value
            : 0;

    private static bool TrySevenZipEntry(
        IEntry entry,
        ArchiveLimits limits,
        int count,
        out string path,
        out bool directory,
        out string? _)
    {
        path = string.Empty;
        directory = entry.IsDirectory;
        _ = null;
        if (count >= limits.MaxEntries)
            throw new ArchiveLimitException($"The archive has more than {limits.MaxEntries} entries.");
        if (entry.IsEncrypted)
            throw new ArchiveLimitException("Encrypted 7z entries are not supported.");
        var name = entry.Key;
        if (string.IsNullOrWhiteSpace(name))
            throw new ArchiveLimitException("A 7z entry has no name.");
        var mode = entry.Attrib ?? 0;
        if (limits.RejectLinks && (mode & 0xF000) == 0xA000)
            throw new ArchiveLimitException($"Archive entry '{name}' is a symbolic link.");
        if (!PathSafety.TryRelative(name, out path))
            throw new PathSafetyException($"Archive entry '{name}' escapes the destination.");
        if (limits.RejectLinks && entry.LinkTarget is { Length: > 0 })
            throw new ArchiveLimitException($"Archive entry '{name}' is a link.");
        return true;
    }

    private static void ExtractSevenZip(
        Stream stream,
        string rootPath,
        string destination,
        string? prefix,
        ArchiveLimits limits,
        ConfinedFileSet set,
        CancellationToken ct)
    {
        using var archive = ArchiveFactory.OpenArchive(stream);
        using var reader = archive.ExtractAllEntries();
        var budget = new ArchiveBudget(limits);
        var count = 0;
        var targets = new HashSet<string>(ArchivePathComparison);
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            if (!TrySevenZipEntry(
                    reader.Entry, limits, count, out var name, out var directory, out _))
                continue;
            count++;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            TrackTarget(targets, relative, name);
            var target = Below(destination, relative);
            if (directory)
            {
                RefuseLinkedEntry(rootPath, target, directory: true);
                set.CreateDirectory(target);
                continue;
            }
            RefuseLinkedEntry(rootPath, target, directory: false);
            EnsureDeclaredFits(reader.Entry.Size, limits.MaxEntryBytes, name);
            using var input = reader.OpenEntryStream();
            using var bounded = new BoundedEntryStream(
                input, reader.Entry.Size, budget, name);
            set.Write(target, bounded, EntryMode(SevenZipMode(reader.Entry)));
        }
        set.Commit();
    }

    private static async Task ExtractSevenZipAsync(
        Stream stream,
        string rootPath,
        string destination,
        string? prefix,
        ArchiveLimits limits,
        ConfinedFileSet set,
        CancellationToken ct)
    {
        await using var archive = await ArchiveFactory.OpenAsyncArchive(stream);
        await using var reader = await archive.ExtractAllEntriesAsync();
        var budget = new ArchiveBudget(limits);
        var count = 0;
        var targets = new HashSet<string>(ArchivePathComparison);
        while (await reader.MoveToNextEntryAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (!TrySevenZipEntry(
                    reader.Entry, limits, count, out var name, out var directory, out _))
                continue;
            count++;
            if (!ApplyPrefix(name, prefix, out var relative))
                continue;
            TrackTarget(targets, relative, name);
            var target = Below(destination, relative);
            if (directory)
            {
                RefuseLinkedEntry(rootPath, target, directory: true);
                set.CreateDirectory(target);
                continue;
            }
            RefuseLinkedEntry(rootPath, target, directory: false);
            EnsureDeclaredFits(reader.Entry.Size, limits.MaxEntryBytes, name);
            await using var input = await reader.OpenEntryStreamAsync(ct)
                .ConfigureAwait(false);
            await using var bounded = new BoundedEntryStream(
                input, reader.Entry.Size, budget, name);
            await set.WriteAsync(
                    target, bounded, EntryMode(SevenZipMode(reader.Entry)), ct)
                .ConfigureAwait(false);
        }
        await set.CommitAsync(ct).ConfigureAwait(false);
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
        out bool directory,
        out string? linkTarget)
    {
        path = string.Empty;
        directory = false;
        linkTarget = null;
        if (entry.EntryType is TarEntryType.GlobalExtendedAttributes
            or TarEntryType.ExtendedAttributes)
            return false;
        if (count >= limits.MaxEntries)
            throw new ArchiveLimitException($"The archive has more than {limits.MaxEntries} entries.");
        if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
        {
            if (limits.RejectLinks)
                throw new ArchiveLimitException($"Archive entry '{entry.Name}' is a link.");
            if (entry.EntryType == TarEntryType.HardLink || !limits.AllowRelativeLinks)
                return false;
            if (string.IsNullOrWhiteSpace(entry.LinkName))
                throw new ArchiveLimitException(
                    $"Archive entry '{entry.Name}' has no symbolic link target.");
            if (!PathSafety.TryRelative(entry.Name, out path))
                throw new PathSafetyException(
                    $"Archive entry '{entry.Name}' escapes the destination.");
            linkTarget = entry.LinkName;
            return true;
        }
        if (entry.EntryType is not (TarEntryType.RegularFile
            or TarEntryType.V7RegularFile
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

    /// <summary>Treats a caller's relative destination as a prefix below the trusted root, never
    /// as another root. <c>"."</c> means the root itself; any absolute, drive-qualified or
    /// escaping value is refused.</summary>
    private static string NormalizeDestination(string relativeDestination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeDestination);
        var text = relativeDestination.Replace('\\', '/');
        return text is "." or "./" ? string.Empty : PathSafety.Relative(text);
    }

    private static string Below(string destination, string relative) =>
        destination.Length == 0 ? relative : destination + "/" + relative;

    private static readonly StringComparer ArchivePathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static void TrackTarget(HashSet<string> targets, string relative, string name)
    {
        if (!targets.Add(relative))
        {
            throw new ArchiveLimitException(
                $"Archive entry '{name}' duplicates the target '{relative}'.");
        }
    }

    private static void RefuseLinkedEntry(string root, string relative, bool directory)
    {
        var current = root;
        var segments = relative.Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            RefuseLinkedDirectory(current, relative);
        }
        if (directory)
            RefuseLinkedDirectory(Path.Combine(root, relative), relative);
    }

    private static void RefuseLinkedDirectory(string path, string entry)
    {
        // A dangling link is exactly the case Directory.Exists reports false for. Inspect the link
        // itself so creating a child cannot resolve through it.
        if (new DirectoryInfo(path).LinkTarget is not null
            || (Directory.Exists(path)
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
        {
            throw new PathSafetyException(
                $"Archive entry '{entry}' would be extracted through symbolic link '{path}'.");
        }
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

    private static void EnsureDeclaredFits(long declaredLength, long entryLimit, string entryName)
    {
        if (declaredLength < 0 || declaredLength > entryLimit)
            throw EntryTooLarge(entryName);
    }

    private static UnixFileMode? EntryMode(int mode)
    {
        // Package content is admitted, not authored by the installing user. Preserve the ordinary
        // read/execute bits but never publish a file another local account can rewrite: a
        // world-writable launcher binary or module assembly would let that account replace trusted
        // code before the next start.
        const int writableByAnother = 0x012; // 0o020 group write | 0o002 other write
        var permissions = mode & 0x1FF & ~writableByAnother;
        return OperatingSystem.IsWindows() || permissions == 0
            ? null
            : (UnixFileMode)permissions;
    }

    /// <summary>One archive entry exposed as a stream, charging the shared budget and enforcing
    /// the declared length while <see cref="ConfinedFileSet"/> copies it into its staging file.</summary>
    internal sealed class BoundedEntryStream(
        Stream input,
        long declaredLength,
        ArchiveBudget budget,
        string entryName) : Stream
    {
        private long _consumed;
        private bool _finished;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => declaredLength;

        public override long Position
        {
            get => _consumed;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0)
                return 0;
            if (_consumed >= declaredLength)
                return Finish();
            var remaining = budget.Remaining;
            if (remaining <= 0)
                throw TotalTooLarge();
            var want = (int)Math.Min(
                buffer.Length,
                Math.Min(declaredLength - _consumed, remaining));
            var read = input.Read(buffer[..want]);
            if (read <= 0)
                throw Truncated(entryName);
            budget.Charge(read);
            _consumed += read;
            return read;
        }

        public override int ReadByte()
        {
            Span<byte> one = stackalloc byte[1];
            return Read(one) == 0 ? -1 : one[0];
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return 0;
            if (_consumed >= declaredLength)
                return Finish();
            var remaining = budget.Remaining;
            if (remaining <= 0)
                throw TotalTooLarge();
            var want = (int)Math.Min(
                buffer.Length,
                Math.Min(declaredLength - _consumed, remaining));
            var read = await input
                .ReadAsync(buffer[..want], cancellationToken)
                .ConfigureAwait(false);
            if (read <= 0)
                throw Truncated(entryName);
            budget.Charge(read);
            _consumed += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                input.Dispose();
            base.Dispose(disposing);
        }

        private int Finish()
        {
            if (_finished)
                return 0;
            _finished = true;
            if (input.ReadByte() >= 0)
                throw ExpandedBeyondDeclared(entryName);
            return 0;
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

    /// <summary>Shared per-archive byte budget. It is charged with bytes actually copied, so an
    /// entry cannot borrow against a declared length it does not honour.</summary>
    internal sealed class ArchiveBudget(ArchiveLimits limits)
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
        SevenZip,
    }

    private sealed record ArchiveSource(Stream Stream, ArchiveFormat Format) : IDisposable
    {
        public void Dispose() => Stream.Dispose();
    }
}

/// <summary>A limit or unsupported entry type was found in an archive.</summary>
public sealed class ArchiveLimitException(string message) : Exception(message);
