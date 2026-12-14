using System.Text;
using System.Text.Json;
using Re.Product;

namespace Re.GameKit;

/// <summary>One journaled operation. It carries enough to undo the effect without the planner:
/// the target, the digest the executor verified, and the path holding the moved-aside bytes.</summary>
internal sealed record ContentJournalOperation(
    string Kind,
    string RootId,
    string RelativePath,
    string? EntryId,
    string? ExpectedSha256,
    string? UndoPath);

/// <summary>An append-only journal line. One shape keeps the reader simple; unused members are
/// omitted or null.</summary>
internal sealed record ContentJournalLine(
    string Type,
    int Version = 0,
    string? OperationId = null,
    string? PlanHash = null,
    int Count = 0,
    int Index = 0,
    ContentJournalOperation? Operation = null,
    string? Phase = null,
    string? Path = null,
    bool Complete = false,
    string? Revision = null);

/// <summary>A parsed journal. <see cref="Done"/> is the set of entries whose effect ran; recovery
/// undoes exactly those, in reverse order.</summary>
internal sealed record ParsedJournal(
    string OperationId,
    string PlanHash,
    IReadOnlyDictionary<int, ContentJournalOperation> Entries,
    IReadOnlySet<int> Done,
    string Phase,
    bool Closed,
    string? Revision,
    IReadOnlyList<string> Folders);

/// <summary>An append-only, fsynced journal. Each line is published with one flush so a power loss
/// can only tear the newest line; the reader drops a torn last line and refuses any other damage.
/// The journal lives only for one run: a completed run removes it, an interrupted run leaves it for
/// the next apply under the same lock to roll back.</summary>
internal sealed class ContentDeploymentJournal : IDisposable
{
    internal const string PhaseApplying = "applying";
    internal const string PhaseRollingBack = "rolling-back";

    private readonly string _path;
    private readonly FileStream _stream;
    private bool _disposed;

    private ContentDeploymentJournal(string path, FileStream stream)
    {
        _path = path;
        _stream = stream;
    }

    internal static ContentDeploymentJournal Create(
        string stateDirectory,
        string operationId,
        string planHash,
        int entryCount,
        string? revision = null)
    {
        var path = Path.Combine(stateDirectory, ContentDeploymentStore.JournalName);
        FileStream stream;
        try
        {
            stream = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                16 * 1024, FileOptions.WriteThrough);
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid,
                $"The journal '{path}' already exists; a previous run was not recovered.");
        }

        var journal = new ContentDeploymentJournal(path, stream);
        try
        {
            journal.Append(new ContentJournalLine(
                "header",
                Version: 1,
                OperationId: operationId,
                PlanHash: planHash,
                Count: entryCount,
                Revision: revision));
            journal.Append(new ContentJournalLine("phase", Phase: PhaseApplying));
        }
        catch
        {
            journal.Dispose();
            TryDelete(path);
            throw;
        }

        DurableFileSystem.FlushDirectory(stateDirectory);
        return journal;
    }

    internal void Done(int index) =>
        Append(new ContentJournalLine("done", Index: index));

    internal void AppendEntry(int index, ContentJournalOperation operation) =>
        Append(new ContentJournalLine("entry", Index: index, Operation: operation));

    internal void Undone(int index) =>
        Append(new ContentJournalLine("undone", Index: index));

    internal void Phase(string phase) =>
        Append(new ContentJournalLine("phase", Phase: phase));

    internal void Folder(string path) =>
        Append(new ContentJournalLine("folder", Path: path));

    internal void Close()
    {
        Append(new ContentJournalLine("close", Complete: true));
        _stream.Flush(flushToDisk: true);
    }

    internal void Delete()
    {
        Dispose();
        TryDelete(_path);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stream.Dispose();
    }

    /// <summary>Reads a journal. Missing means no run to recover; a torn last line is dropped; any
    /// other malformed line or an unsupported header fails closed with the journal path.</summary>
    internal static ParsedJournal? Read(string stateDirectory)
    {
        var path = Path.Combine(stateDirectory, ContentDeploymentStore.JournalName);
        if (!File.Exists(path))
            return null;

        string text;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (true)
        {
            try
            {
                text = RegularFile.ReadAllText(path);
                break;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                // Windows closes a killed process's file handles asynchronously; recovery starts
                // as soon as the process is gone, so give the kernel a moment to publish the file.
                Thread.Sleep(50);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw Invalid(path, exception.Message, exception);
            }
        }

        if (string.IsNullOrWhiteSpace(text))
            return EmptyInterruptedRun();

        var lines = text.Split('\n');
        var length = lines.Length;
        if (length > 0 && lines[^1].Length == 0)
            length--;
        if (length == 0)
            return EmptyInterruptedRun();

        var parsed = new List<ContentJournalLine?>(length);
        for (var index = 0; index < length; index++)
        {
            var line = lines[index].TrimEnd('\r');
            if (line.Length == 0)
            {
                throw Invalid(path, $"The journal line {index + 1} is empty.", null);
            }

            try
            {
                parsed.Add(JsonSerializer.Deserialize<ContentJournalLine>(
                    line, AtomicFile.JsonOptions));
            }
            catch (JsonException exception)
            {
                if (index == length - 1)
                {
                    // A crash can tear the newest line; it never ran to completion, so dropping it
                    // is safe. Any earlier damage means the journal cannot be trusted.
                    parsed.Add(null);
                    break;
                }

                throw Invalid(
                    path,
                    $"The journal line {index + 1} is malformed: {exception.Message}",
                    exception);
            }
        }

        if (parsed.Count == 1 && parsed[0] is null)
        {
            // The first line was torn before the header completed. No effect can have run.
            return EmptyInterruptedRun();
        }

        var header = parsed.Count > 0 ? parsed[0] : null;
        if (header is null
            || header.Type != "header"
            || header.Version != 1
            || string.IsNullOrWhiteSpace(header.OperationId)
            || string.IsNullOrWhiteSpace(header.PlanHash))
        {
            throw Invalid(path, "The journal header is missing or unsupported.", null);
        }

        if (!PathSafety.TryFileStem(header.OperationId, 128, out var operationIdReason))
        {
            throw Invalid(
                path,
                $"The journal operation id is not a safe backup directory name: "
                + operationIdReason,
                null);
        }

        var entries = new Dictionary<int, ContentJournalOperation>();
        var done = new HashSet<int>();
        var folders = new List<string>();
        var phase = PhaseApplying;
        var closed = false;
        for (var index = 1; index < parsed.Count; index++)
        {
            var line = parsed[index];
            if (line is null)
                break;
            switch (line.Type)
            {
                case "entry" when line.Operation is { } operation:
                    entries[line.Index] = operation;
                    break;
                case "done":
                    done.Add(line.Index);
                    break;
                case "undone":
                    done.Remove(line.Index);
                    break;
                case "phase" when line.Phase is PhaseApplying or PhaseRollingBack:
                    phase = line.Phase;
                    break;
                case "folder" when line.Path is { Length: > 0 }:
                    folders.Add(line.Path);
                    break;
                case "close":
                    closed = line.Complete;
                    break;
                default:
                    throw Invalid(
                        path,
                        $"The journal line {index + 1} has an unknown shape.",
                        null);
            }
        }

        return new ParsedJournal(
            header.OperationId,
            header.PlanHash,
            entries,
            done,
            phase,
            closed,
            header.Revision,
            folders);
    }

    private void Append(ContentJournalLine line)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, AtomicFile.JsonOptions));
        _stream.Write(bytes);
        _stream.WriteByte((byte)'\n');
        _stream.Flush(flushToDisk: true);
    }

    /// <summary>A journal that never reached a complete header cannot describe an effect. Recovery
    /// must delete it and report a rolled-back run instead of blocking every later mutation.</summary>
    private static ParsedJournal EmptyInterruptedRun() => new(
        string.Empty,
        string.Empty,
        new Dictionary<int, ContentJournalOperation>(),
        new HashSet<int>(),
        PhaseApplying,
        Closed: false,
        Revision: null,
        Folders: []);

    private static ContentCapabilityException Invalid(
        string path,
        string message,
        Exception? inner) =>
        new(ContentDeploymentErrorCodes.JournalInvalid, $"{message} Journal: '{path}'.");

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                DurableFileSystem.FlushDirectory(Path.GetDirectoryName(path));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Recovery runs again next time; a leftover journal is evidence, not corruption.
        }
    }
}
