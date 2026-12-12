namespace Re.GameKit;

/// <summary>Applies several file writes and deletions as one set. Every payload is staged beside
/// its destination, then the set is committed by moving the current files aside and moving the
/// staged files in. A failure during commit restores the previous files in reverse order, so a
/// caller never leaves one artifact from a coordinated install behind.</summary>
public sealed class AtomicFileSet : IDisposable
{
    private sealed class Entry(string path)
    {
        public string Path { get; } = System.IO.Path.GetFullPath(path);
        public bool Write { get; set; }
        public string? Staged { get; set; }
        public string? Backup { get; set; }
        public bool Applied { get; set; }
    }

    private readonly List<Entry> _entries = [];
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
    private bool _committed;
    private bool _disposed;
    private bool _rollbackFailed;

    /// <summary>The number of writes and deletions staged in this set.</summary>
    public int Count => _entries.Count;

    /// <summary>Stages a byte payload for <paramref name="path"/>.</summary>
    public void Write(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode = null)
    {
        var entry = Add(path);
        var temporary = Temporary(entry.Path);
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            ApplyMode(temporary, entry.Path, mode);
            entry.Write = true;
            entry.Staged = temporary;
        }
        catch
        {
            TryDelete(temporary);
            Discard(entry);
            throw;
        }
    }

    /// <summary>Stages a byte payload asynchronously for <paramref name="path"/>.</summary>
    public async Task WriteAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        var entry = Add(path);
        var temporary = Temporary(entry.Path);
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            ApplyMode(temporary, entry.Path, mode);
            entry.Write = true;
            entry.Staged = temporary;
        }
        catch
        {
            TryDelete(temporary);
            Discard(entry);
            throw;
        }
    }

    /// <summary>Stages a copy of an existing file without reading it into memory.</summary>
    public void CopyFrom(string path, string source, UnixFileMode? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        RegularFile.EnsureRegular(source);
        var entry = Add(path);
        var temporary = Temporary(entry.Path);
        try
        {
            using (var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.SequentialScan))
            using (var output = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.WriteThrough))
            {
                input.CopyTo(output, 81920);
                output.Flush(flushToDisk: true);
            }
            ApplyMode(temporary, entry.Path, mode);
            entry.Write = true;
            entry.Staged = temporary;
        }
        catch
        {
            TryDelete(temporary);
            Discard(entry);
            throw;
        }
    }

    /// <summary>Stages a streaming copy of an existing file without reading it into memory.</summary>
    public async Task CopyFromAsync(
        string path,
        string source,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var entry = Add(path);
        var temporary = Temporary(entry.Path);
        try
        {
            await using (var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await input.CopyToAsync(output, 81920, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            ApplyMode(temporary, entry.Path, mode);
            entry.Write = true;
            entry.Staged = temporary;
        }
        catch
        {
            TryDelete(temporary);
            Discard(entry);
            throw;
        }
    }

    /// <summary>Stages a deletion. An absent destination is a successful no-op at commit time.</summary>
    public void Remove(string path) => Add(path).Write = false;

    /// <summary>Commits every staged write and deletion, or restores the previous files.</summary>
    public void Commit()
    {
        EnsureReady();
        try
        {
            foreach (var entry in _entries)
            {
                if (Directory.Exists(entry.Path))
                {
                    throw new IOException(
                        $"Cannot replace '{entry.Path}' because it is a directory.");
                }
                if (File.Exists(entry.Path))
                {
                    entry.Backup = Backup(entry.Path);
                    File.Move(entry.Path, entry.Backup);
                }
                if (entry.Write)
                {
                    if (entry.Staged is null)
                        throw new InvalidOperationException($"'{entry.Path}' has no staged bytes.");
                    File.Move(entry.Staged, entry.Path, overwrite: false);
                    entry.Staged = null;
                }
                entry.Applied = true;
            }
            _committed = true;
            CleanupBackups();
        }
        catch (Exception failure)
        {
            var rollback = Rollback();
            if (rollback.Count > 0)
            {
                _rollbackFailed = true;
                throw new IOException(
                    "The file set could not be applied and its rollback also failed.",
                    new AggregateException([failure, .. rollback]));
            }
            throw;
        }
    }

    /// <summary>Discards staged payloads and any backup that no rollback needed.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var entry in _entries)
            TryDelete(entry.Staged);
        if (!_rollbackFailed)
            CleanupBackups();
    }

    private Entry Add(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureReady();
        var entry = new Entry(path);
        if (!_paths.Add(entry.Path))
            throw new InvalidOperationException($"'{entry.Path}' is already in this file set.");
        _entries.Add(entry);
        return entry;
    }

    private void Discard(Entry entry)
    {
        _paths.Remove(entry.Path);
        _entries.Remove(entry);
    }

    private void EnsureReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_committed)
            throw new InvalidOperationException("The file set has already been committed.");
    }

    private List<Exception> Rollback()
    {
        var errors = new List<Exception>();
        for (var index = _entries.Count - 1; index >= 0; index--)
        {
            var entry = _entries[index];
            try
            {
                if (entry.Applied && entry.Write && File.Exists(entry.Path))
                    File.Delete(entry.Path);
                if (entry.Backup is { } backup && File.Exists(backup))
                {
                    if (File.Exists(entry.Path))
                        File.Delete(entry.Path);
                    File.Move(backup, entry.Path);
                    entry.Backup = null;
                }
                entry.Applied = false;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                errors.Add(exception);
            }
        }
        return errors;
    }

    private void CleanupBackups()
    {
        foreach (var entry in _entries)
            TryDelete(entry.Backup);
    }

    private static string Temporary(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        return Path.Combine(
            directory,
            "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("n") + ".tmp");
    }

    private static string Backup(string path) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("n") + ".bak");

    private static void ApplyMode(string temporary, string destination, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        if (mode is { } requested)
        {
            File.SetUnixFileMode(temporary, requested);
            return;
        }
        if (!File.Exists(destination))
            return;
        try
        {
            File.SetUnixFileMode(temporary, File.GetUnixFileMode(destination));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The destination mode is advisory; the atomic replace still succeeds.
        }
    }

    private static void TryDelete(string? path)
    {
        if (path is null)
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the caller reports the useful failure.
        }
    }
}
