using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Re.GameKit;

/// <summary>A cross-process lock and a recoverable multi-path directory/file transaction.
///
/// The transaction is used by module deployment and launcher updates. Every target is planned
/// before the first move; a journal written beside the lock names the targets, staged payloads,
/// backups and whether a target existed. Commit moves the current target to its backup and then
/// the staged payload into place. A crash at any point leaves the journal, and the next operation
/// under the same lock rolls the incomplete set back. A committed journal is removed and the
/// backups stay for the caller's rollback command.</summary>
internal sealed class DeliveryTransaction : IDisposable
{
    private const int SchemaVersion = 1;
    private const int MaximumJournalEntries = 10_000;
    private const string Prepared = "prepared";
    private const string Committed = "committed";
    private const string RolledBack = "rolled-back";
    private const string RollbackFailed = "rollback-failed";
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(60);

    private sealed record Entry(
        string Target,
        string Staged,
        string? Backup,
        bool TargetExisted);

    private sealed record JournalEntry(
        string Target,
        string Staged,
        string? Backup,
        bool TargetExisted);

    private sealed record Journal(
        int SchemaVersion,
        string Operation,
        string State,
        IReadOnlyList<JournalEntry> Entries);

    private readonly string _journalDirectory;
    private readonly string _root;
    private readonly string _journalPath;
    private readonly FileStream _lock;
    private readonly List<Entry> _entries = [];
    private bool _committed;
    private bool _disposed;
    private bool _rollbackFailed;

    private DeliveryTransaction(string journalDirectory, string operation, FileStream lockStream)
    {
        _journalDirectory = Path.GetFullPath(journalDirectory);
        _root = RootFor(_journalDirectory);
        _journalPath = Path.Combine(
            _journalDirectory,
            $"{SafeName(operation)}-{Guid.NewGuid():N}.json");
        _lock = lockStream;
    }

    /// <summary>The tree a journal may name. A journal always lives in the root's own
    /// <c>.transactions</c> directory, so its parent is the only tree recovery may touch. Treating
    /// the journal as data rather than as executable instructions keeps a hand-written or damaged
    /// file from deleting or moving a path the transaction never owned.</summary>
    private static string RootFor(string journalDirectory) =>
        Directory.GetParent(journalDirectory)?.FullName ?? journalDirectory;

    /// <summary>Acquires the root's mutation lock, recovers an interrupted transaction, and starts
    /// a new journal. The lock is held until <see cref="Dispose"/>.</summary>
    public static DeliveryTransaction Begin(
        string journalDirectory,
        string operation,
        TimeSpan? lockTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        Directory.CreateDirectory(journalDirectory);
        var lockStream = AcquireLock(
            Path.Combine(journalDirectory, ".lock"),
            lockTimeout ?? DefaultLockTimeout);
        try
        {
            RecoverJournals(journalDirectory);
            return new DeliveryTransaction(journalDirectory, operation, lockStream);
        }
        catch
        {
            lockStream.Dispose();
            throw;
        }
    }

    /// <summary>Recovers interrupted transactions under the same lock without starting one.</summary>
    public static void Recover(string journalDirectory, TimeSpan? lockTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalDirectory);
        if (!Directory.Exists(journalDirectory))
            return;

        using var lockStream = AcquireLock(
            Path.Combine(journalDirectory, ".lock"),
            lockTimeout ?? DefaultLockTimeout);
        RecoverJournals(journalDirectory);
    }

    /// <summary>Plans one target. A target that exists now needs a backup path that does not.</summary>
    public void Plan(string target, string staged, string? backup = null)
    {
        EnsureReady();
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(staged);
        var fullTarget = Confine(target, nameof(target));
        // A staged payload may live in a caller-owned temporary tree (module rollback stages in
        // /tmp); it is the source of a move into the root, never a path recovery deletes.
        var fullStaged = Path.GetFullPath(staged);
        if (_entries.Any(entry => string.Equals(entry.Target, fullTarget, StringComparison.Ordinal)))
            throw new InvalidOperationException($"'{fullTarget}' is already planned.");
        if (!PathExists(fullStaged))
            throw new FileNotFoundException($"The staged path '{fullStaged}' does not exist (target '{fullTarget}').", fullStaged);

        var existed = PathExists(fullTarget);
        string? fullBackup = null;
        if (backup is not null)
        {
            fullBackup = Confine(backup, nameof(backup));
            if (PathExists(fullBackup))
                throw new IOException($"The backup path '{fullBackup}' already exists.");
        }

        if (existed && fullBackup is null)
            throw new InvalidOperationException(
                $"'{fullTarget}' exists, so the transaction needs a backup path.");
        if (string.Equals(fullTarget, fullStaged, StringComparison.Ordinal))
            throw new InvalidOperationException("The staged path and target must differ.");

        _entries.Add(new Entry(fullTarget, fullStaged, fullBackup, existed));
    }

    /// <summary>Full path, inside <see cref="_root"/>, with no symbolic-link component. A lexical
    /// containment check alone would follow a parent link at move time, so every existing component
    /// is inspected for a reparse point before the path can enter a journal.</summary>
    private string Confine(string path, string parameter)
    {
        var full = Path.GetFullPath(path);
        if (!IsConfinedPath(_root, full))
        {
            throw new InvalidOperationException(
                $"The {parameter} path '{full}' is outside transaction root '{_root}' or crosses a "
                + "symbolic link.");
        }
        return full;
    }

    private static bool IsConfinedPath(string root, string fullPath)
    {
        if (string.Equals(root, fullPath, StringComparison.Ordinal)
            || !PathSafety.IsWithin(root, fullPath))
        {
            return false;
        }

        var relative = Path.GetRelativePath(root, fullPath);
        var current = root;
        foreach (var segment in relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!PathExists(current))
                break;
            try
            {
                if (new FileInfo(current).LinkTarget is not null
                    || new DirectoryInfo(current).LinkTarget is not null
                    || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Moves every planned target aside and every staged payload into place, or restores
    /// the previous state. The journal makes the same rollback possible after a process crash.</summary>
    public void Commit()
    {
        EnsureReady();
        if (_entries.Count == 0)
        {
            _committed = true;
            return;
        }

        WriteJournal(Prepared);
        try
        {
            foreach (var entry in _entries)
            {
                if (PathExists(entry.Target))
                {
                    var backup = entry.Backup
                        ?? throw new InvalidOperationException(
                            $"'{entry.Target}' appeared after planning and has no backup.");
                    EnsureParent(backup);
                    MovePath(entry.Target, backup);
                    FlushDirectory(Path.GetDirectoryName(entry.Target)!);
                    FlushDirectory(Path.GetDirectoryName(backup)!);
                }

                EnsureParent(entry.Target);
                MovePath(entry.Staged, entry.Target);
                FlushDirectory(Path.GetDirectoryName(entry.Target)!);
            }

            WriteJournal(Committed);
            _committed = true;
            TryDelete(_journalPath);
        }
        catch (Exception failure)
        {
            var rollback = RollbackEntries(_entries);
            if (rollback.Count > 0)
            {
                _rollbackFailed = true;
                TryWriteJournal(RollbackFailed);
                throw new IOException(
                    "The delivery transaction could not be committed and its rollback failed.",
                    new AggregateException([failure, .. rollback]));
            }

            TryWriteJournal(RolledBack);
            TryDelete(_journalPath);
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!_committed && !_rollbackFailed)
            TryDelete(_journalPath);
        _lock.Dispose();
    }

    private static void RecoverJournals(string journalDirectory)
    {
        foreach (var path in Directory.EnumerateFiles(journalDirectory, "*.json")
                     .Order(StringComparer.Ordinal))
        {
            Journal? journal;
            try
            {
                journal = JsonSerializer.Deserialize<Journal>(
                    RegularFile.ReadAllText(path),
                    AtomicFile.JsonOptions);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                throw new IOException(
                    $"Cannot recover '{path}': the delivery journal is unreadable.",
                    exception);
            }

            if (journal is null
                || journal.SchemaVersion != SchemaVersion
                || journal.State is not (Prepared or Committed or RolledBack or RollbackFailed)
                || journal.Entries is null
                || journal.Entries.Count > MaximumJournalEntries)
            {
                throw new IOException(
                    $"Cannot recover '{path}': unsupported delivery journal.");
            }

            if (string.Equals(journal.State, Committed, StringComparison.Ordinal))
            {
                TryDelete(path);
                continue;
            }

            var root = RootFor(Path.GetFullPath(journalDirectory));
            var entries = new Entry[journal.Entries.Count];
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = journal.Entries[index]
                    ?? throw new IOException(
                        $"Cannot recover '{path}': the delivery journal has a null entry.");
                var target = Path.GetFullPath(entry.Target);
                var staged = Path.GetFullPath(entry.Staged);
                if (entry.Backup is { } declaredBackup)
                {
                    var backup = Path.GetFullPath(declaredBackup);
                    if (!IsConfinedPath(root, backup))
                    {
                        throw new IOException(
                            $"Cannot recover '{path}': backup '{backup}' is outside transaction "
                            + $"root '{root}' or crosses a symbolic link.");
                    }

                    entry = entry with { Backup = backup };
                }

                if (!IsConfinedPath(root, target))
                {
                    throw new IOException(
                        $"Cannot recover '{path}': target '{target}' is outside transaction root "
                        + $"'{root}' or crosses a symbolic link.");
                }

                entries[index] = new Entry(target, staged, entry.Backup, entry.TargetExisted);
            }
            var errors = RollbackEntries(entries);
            if (errors.Count > 0)
            {
                throw new IOException(
                    $"The interrupted delivery transaction '{journal.Operation}' could not be "
                    + "rolled back.",
                    new AggregateException(errors));
            }

            TryDelete(path);
        }
    }

    /// <summary>Rolls back from the filesystem, not from in-memory flags, so it also works for a
    /// journal whose process died between two moves.</summary>
    private static List<Exception> RollbackEntries(IEnumerable<Entry> entries)
    {
        var errors = new List<Exception>();
        foreach (var entry in entries.Reverse())
        {
            try
            {
                if (entry.Backup is not null && PathExists(entry.Backup))
                {
                    if (PathExists(entry.Target))
                        DeletePath(entry.Target);
                    EnsureParent(entry.Target);
                    MovePath(entry.Backup, entry.Target);
                    FlushDirectory(Path.GetDirectoryName(entry.Target)!);
                }
                else if (!entry.TargetExisted && PathExists(entry.Target))
                {
                    DeletePath(entry.Target);
                    FlushDirectory(Path.GetDirectoryName(entry.Target)!);
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                errors.Add(exception);
            }
        }

        return errors;
    }

    private void WriteJournal(string state)
    {
        var journal = new Journal(
            SchemaVersion,
            Path.GetFileNameWithoutExtension(_journalPath),
            state,
            _entries.Select(entry => new JournalEntry(
                entry.Target,
                entry.Staged,
                entry.Backup,
                entry.TargetExisted)).ToArray());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(journal, AtomicFile.JsonOptions);
        AtomicFile.Write(_journalPath, bytes);
        FlushDirectory(_journalDirectory);
    }

    private void TryWriteJournal(string state)
    {
        try
        {
            WriteJournal(state);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // The original failure is the actionable one; a left journal is re-read next time.
        }
    }

    private static FileStream AcquireLock(string path, TimeSpan timeout)
    {
        var started = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException) when (started.Elapsed < timeout)
            {
                Thread.Sleep(25);
            }
            catch (IOException exception)
            {
                throw new IOException(
                    $"Another delivery operation holds '{path}'.", exception);
            }
        }
    }

    private void EnsureReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_committed)
            throw new InvalidOperationException("The delivery transaction is already committed.");
    }

    private static bool PathExists(string path) => Directory.Exists(path) || File.Exists(path);

    private static void MovePath(string source, string destination)
    {
        if (Directory.Exists(source))
            Directory.Move(source, destination);
        else
            File.Move(source, destination);
    }

    private static void DeletePath(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else if (File.Exists(path))
            File.Delete(path);
    }

    private static void EnsureParent(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
    }

    private static string SafeName(string operation)
    {
        var chars = operation
            .Select(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.'
                ? character
                : '-')
            .ToArray();
        return new string(chars);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // A committed journal is harmless; the next recovery deletes it.
        }
    }

    /// <summary>Best-effort directory fsync. Linux filesystems need it for a rename to survive a
    /// power loss; a platform without the call keeps the transaction's logical guarantees.</summary>
    private static void FlushDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
            return;
        var descriptor = -1;
        try
        {
            descriptor = Open(directory, 0);
            if (descriptor >= 0)
                _ = Fsync(descriptor);
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or MarshalDirectiveException)
        {
            // The platform has no libc directory fsync; the rename is still atomic.
        }
        finally
        {
            if (descriptor >= 0)
                _ = Close(descriptor);
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int descriptor);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
}
