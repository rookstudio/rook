using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>Host-owned process sessions with captured output, bounded retention and explicit stop.
/// One JSON record per session is written under the log root, so a session started by one process
/// is still listable, readable and stoppable from another that shares the directory. A session
/// retains no arguments, environment values or secrets: a later process can find, read and stop the
/// child but cannot reconstruct its invocation.</summary>
public sealed class LocalProcessSessions : IProcessSessions, IAsyncDisposable
{
    internal const string RunningState = "running";
    internal const string ExitedState = "exited";
    internal const string FailedState = "failed";
    internal const string StoppedState = "stopped";

    internal const int SchemaVersion = 1;
    private const int TerminalRetention = 100;

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly string _logRoot;
    private readonly bool _leaveRunningOnDispose;
    private readonly ConcurrentDictionary<string, LocalProcessSession> _sessions =
        new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Creates the host over a directory for per-session records and logs.</summary>
    /// <param name="logRoot">Directory holding one <c>&lt;id&gt;.json</c> and one
    /// <c>&lt;id&gt;.log</c> per session.</param>
    /// <param name="leaveRunningOnDispose">Whether disposing this host leaves running children
    /// alive. The default stops them, matching <see cref="IProcessSession"/>'s contract; a daemon or
    /// a detached launch opts in so the durable record outlives the process that started it.</param>
    public LocalProcessSessions(string logRoot, bool leaveRunningOnDispose = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logRoot);
        _logRoot = Path.GetFullPath(logRoot);
        _leaveRunningOnDispose = leaveRunningOnDispose;
    }

    /// <summary>Creates the ledger only when a session actually needs to write. Read-only commands
    /// construct this host but must not pay for a directory and a chmod.</summary>
    private void EnsureRoot()
    {
        Directory.CreateDirectory(_logRoot);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                _logRoot,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <inheritdoc />
    public Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec, CancellationToken ct = default) =>
        StartSessionAsync(spec, ct);

    /// <inheritdoc />
    public IReadOnlyList<IProcessSession> List()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AdoptRecords();
        foreach (var session in _sessions.Values)
            session.Refresh();
        Prune();
        return _sessions.Values.OrderBy(session => session.Id, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public IProcessSession? Find(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSafeId(id))
            return null;
        if (!_sessions.ContainsKey(id))
            AdoptRecord(id);
        if (!_sessions.TryGetValue(id, out var session))
            return null;
        session.Refresh();
        return session;
    }

    /// <summary>A session id is a file stem, never a path. Rejecting separators and dot segments
    /// before combining keeps Find/Prune/Persist inside the ledger root.</summary>
    private static bool IsSafeId(string? id) =>
        id is { Length: > 0 and <= 128 }
        && id.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    internal async Task<ManagedProcessStatus> StartManagedAsync(
        ManagedProcessSpec spec, CancellationToken ct)
    {
        var session = (LocalProcessSession)await StartSessionAsync(
            new ProcessSessionSpec(
                spec.Executable,
                spec.Arguments,
                spec.WorkingArea,
                spec.Environment)
            {
                Censor = spec.Censor,
                ScrubSensitiveEnvironment = spec.ScrubSensitiveEnvironment,
            },
            ct).ConfigureAwait(false);
        return session.Status();
    }

    internal IReadOnlyList<ManagedProcessStatus> ListStatuses()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return List().OfType<LocalProcessSession>().Select(session => session.Status()).ToArray();
    }

    internal ManagedProcessStatus? FindStatus(string id) =>
        Find(id) is LocalProcessSession session ? session.Status() : null;

    internal Task StopManagedAsync(string id, CancellationToken ct) =>
        Require(id).StopAsync(ct);

    internal Task<string> ReadManagedOutputAsync(string id, int maxChars, CancellationToken ct) =>
        Require(id).ReadOutputAsync(maxChars, ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var session in _sessions.Values)
            await session.DisposeAsync().ConfigureAwait(false);
    }

    private LocalProcessSession Require(string id) =>
        Find(id) as LocalProcessSession
        ?? throw new KeyNotFoundException($"process session '{id}' does not exist");

    private async Task<IProcessSession> StartSessionAsync(
        ProcessSessionSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        EnsureRoot();
        var id = $"proc-{Guid.NewGuid():N}";
        var session = new LocalProcessSession(
            id, _logRoot, spec, _leaveRunningOnDispose, Persist);
        if (!_sessions.TryAdd(id, session))
            throw new InvalidOperationException($"process session id '{id}' is already in use");
        try
        {
            session.Start();
        }
        catch
        {
            _sessions.TryRemove(id, out _);
            await session.DisposeAsync(stop: true).ConfigureAwait(false);
            throw;
        }

        return session;
    }

    internal void Persist(ProcessSessionRecord record)
    {
        WriteRecord(_logRoot, record);
        if (!string.Equals(record.State, RunningState, StringComparison.Ordinal))
            Prune();
    }

    private void AdoptRecords()
    {
        if (!Directory.Exists(_logRoot))
            return;
        foreach (var path in Directory.EnumerateFiles(_logRoot, "*.json"))
            AdoptFile(path);
    }

    private void AdoptRecord(string id)
    {
        if (!Directory.Exists(_logRoot))
            return;
        var path = Path.Combine(_logRoot, id + ".json");
        if (File.Exists(path))
            AdoptFile(path);
    }

    private void AdoptFile(string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
            return; // a linked record would let its JSON name a log outside this ledger
        if (!TryReadRecord(path, out var record))
            return;
        var stem = Path.GetFileNameWithoutExtension(path);
        if (!string.Equals(stem, record.Id, StringComparison.Ordinal)
            || !IsSafeId(record.Id)
            || !IsConfinedLogPath(record.LogPath)
            || _sessions.ContainsKey(record.Id))
        {
            return;
        }
        var adopted = LocalProcessSession.Adopt(record, _logRoot, Persist);
        if (!_sessions.TryAdd(record.Id, adopted))
            adopted.DisposeResources();
    }

    private bool IsConfinedLogPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var prefix = Path.TrimEndingDirectorySeparator(_logRoot)
                + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private void Prune()
    {
        // Callers have just adopted or written the ledger, so the in-memory records are the same
        // files a second directory walk would parse again.
        var records = _sessions.Values
            .Select(session => session.Record)
            .Where(record => !string.Equals(record.State, RunningState, StringComparison.Ordinal))
            .ToArray();
        if (records.Length <= TerminalRetention)
            return;
        foreach (var record in records
            .OrderByDescending(item => item.StartedAt)
            .Skip(TerminalRetention))
        {
            TryDelete(Path.Combine(_logRoot, record.Id + ".json"));
            TryDelete(Path.Combine(_logRoot, record.Id + ".log"));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Retention is a bound, not a correctness gate; a busy log survives to the next pass.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Record writers run from more than one session instance (a stopping adopted session and the
    // owner that still completes its child), so same-process writes serialize instead of racing the
    // Windows atomic-replace primitive.
    private static readonly object RecordWriteGate = new();

    internal static void WriteRecord(string logRoot, ProcessSessionRecord record)
    {
        if (!IsSafeId(record.Id))
            throw new ArgumentException(
                $"'{record.Id}' is not a valid process-session id.", nameof(record));
        var path = Path.Combine(logRoot, record.Id + ".json");
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions);
        using (var stream = new FileStream(
            temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        // Windows' MoveFileEx refuses to replace a destination another reader has open, even with
        // delete sharing; the record is read by status callers while a stopping session rewrites
        // it. File.Replace is the Windows atomic-replace primitive for that case, and a concurrent
        // writer can still hold the destination for an instant, so both serialize and retry.
        lock (RecordWriteGate)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (OperatingSystem.IsWindows() && File.Exists(path))
                        File.Replace(temp, path, destinationBackupFileName: null);
                    else
                        File.Move(temp, path, overwrite: true);
                    return;
                }
                catch (Exception exception) when (attempt < 200
                    && exception is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(5);
                }
            }
        }
    }

    internal static bool TryReadRecord(
        string path, out ProcessSessionRecord record)
    {
        record = null!;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = JsonSerializer.Deserialize<ProcessSessionRecord>(stream, JsonOptions);
            if (read is null
                || read.Version != SchemaVersion
                || string.IsNullOrWhiteSpace(read.Id)
                || string.IsNullOrWhiteSpace(read.LogPath))
                return false;
            record = read;
            return true;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}

/// <summary>The durable shape of one session. It deliberately carries no arguments, environment
/// values or secrets: a later process can find, read and stop the child without learning how it was
/// invoked.</summary>
internal sealed record ProcessSessionRecord(
    int Version,
    string Id,
    int? ProcessId,
    DateTimeOffset? ProcessStartedAt,
    string? Executable,
    string? WorkingDirectory,
    string LogPath,
    DateTimeOffset StartedAt,
    string State,
    int? ExitCode,
    string? Error,
    int OwnerProcessId,
    DateTimeOffset? EndedAt);

internal sealed class LocalProcessSession : IProcessSession
{
    private const int OutputLimit = 16 * 1024 * 1024;
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(2);

    private readonly string _logRoot;
    private readonly string _logPath;
    private readonly ProcessSessionSpec? _spec;
    private readonly bool _leaveRunningOnDispose;
    private readonly Action<ProcessSessionRecord> _persist;
    private readonly StringBuilder _tail = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _logGate = new(1, 1);
    private readonly long _startedTick = Stopwatch.GetTimestamp();
    private ProcessSessionRecord _record;
    private Process? _process;
    private StreamWriter? _log;
    private Task<ProcessSessionResult>? _completion;
    private Task _stdout = Task.CompletedTask;
    private Task _stderr = Task.CompletedTask;
    private Task _stdin = Task.CompletedTask;
    private bool _adopted;
    private bool _stopRequested;
    private int _disposed;
    private int _closed;

    private LocalProcessSession(
        string id,
        string logRoot,
        string logPath,
        ProcessSessionSpec? spec,
        ProcessSessionRecord record,
        bool leaveRunningOnDispose,
        Action<ProcessSessionRecord> persist)
    {
        Id = id;
        _logRoot = logRoot;
        _logPath = logPath;
        _spec = spec;
        _record = record;
        _leaveRunningOnDispose = leaveRunningOnDispose;
        _persist = persist;
    }

    public LocalProcessSession(
        string id,
        string logRoot,
        ProcessSessionSpec spec,
        bool leaveRunningOnDispose,
        Action<ProcessSessionRecord> persist)
        : this(
            id,
            logRoot,
            Path.Combine(logRoot, id + ".log"),
            spec,
            new ProcessSessionRecord(
                LocalProcessSessions.SchemaVersion,
                id,
                null,
                null,
                Path.GetFileName(spec.Executable),
                spec.WorkingDirectory,
                Path.Combine(logRoot, id + ".log"),
                DateTimeOffset.UtcNow,
                LocalProcessSessions.RunningState,
                null,
                null,
                Environment.ProcessId,
                null),
            leaveRunningOnDispose,
            persist)
    {
    }

    public static LocalProcessSession Adopt(
        ProcessSessionRecord record,
        string logRoot,
        Action<ProcessSessionRecord> persist) =>
        new(
            record.Id,
            logRoot,
            record.LogPath,
            spec: null,
            record,
            leaveRunningOnDispose: true,
            persist)
        {
            _adopted = true,
        };

    public string Id { get; }

    internal ProcessSessionRecord Record => _record;

    public int? ProcessId => _record.ProcessId;

    public bool HasExited
    {
        get
        {
            Refresh();
            return string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal)
                ? false
                : true;
        }
    }

    public int? ExitCode => _record.ExitCode;

    public string? OutputPath => _logPath;

    public void Start()
    {
        var spec = _spec
            ?? throw new InvalidOperationException("an adopted session cannot be started");
        _log = new StreamWriter(
            new FileStream(_logPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };
        // The command output is user and sometimes secret-bearing data; the owning directory is
        // private, but the file is narrowed too so a copied or re-permissioned ledger cannot leak it.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                _logPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var start = new ProcessStartInfo
        {
            FileName = spec.Executable,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = spec.StandardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in spec.Arguments)
            start.ArgumentList.Add(argument);
        if (spec.ScrubSensitiveEnvironment)
        {
            foreach (var name in start.Environment.Keys.ToArray())
                if (SensitiveEnvironment.IsSensitive(name) && !spec.Environment.ContainsKey(name))
                    start.Environment.Remove(name);
        }
        foreach (var (name, value) in spec.Environment)
            start.Environment[name] = value;

        _process = new Process { StartInfo = start };
        try
        {
            if (!_process.Start())
            {
                FailStart("the operating system declined to start the process");
                return;
            }
        }
        catch (Exception error) when (
            error is InvalidOperationException or System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException)
        {
            FailStart(Censor(error.Message));
            return;
        }

        var processId = _process.Id;
        _record = _record with
        {
            ProcessId = processId,
            ProcessStartedAt = TryStartTime(_process),
            StartedAt = DateTimeOffset.UtcNow,
        };
        PersistRecord();

        _stdout = PumpAsync(_process.StandardOutput);
        _stderr = PumpAsync(_process.StandardError);
        if (spec.StandardInput is not null)
            _stdin = WriteStandardInputAsync(_process, spec.StandardInput);
        _completion = CompleteAsync();
    }

    /// <summary>Feeds the bounded UTF-8 input and closes stdin immediately. A helper or child that
    /// exits before consuming the pipe produces a broken pipe; that is not a session failure, the
    /// exit code and output remain authoritative.</summary>
    private static async Task WriteStandardInputAsync(Process process, string input)
    {
        StreamWriter? writer = null;
        try
        {
            writer = process.StandardInput;
            var bytes = Encoding.UTF8.GetBytes(input);
            var stream = writer.BaseStream;
            await stream.WriteAsync(bytes.AsMemory(), CancellationToken.None)
                .ConfigureAwait(false);
            await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException
                or ObjectDisposedException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            try
            {
                writer?.Close();
            }
            catch (Exception exception) when (
                exception is IOException
                    or ObjectDisposedException
                    or InvalidOperationException)
            {
            }
        }
    }

    public void Refresh()
    {
        if (!_adopted
            || !string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal))
            return;
        if (IsAlive(_record.ProcessId, _record.ProcessStartedAt))
            return;

        var endedAt = DateTimeOffset.UtcNow;
        var updated = _record with
        {
            State = LocalProcessSessions.ExitedState,
            Error = "the process exited while the launcher was not observing it",
            EndedAt = endedAt,
        };
        lock (_gate)
        {
            if (!string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal))
                return;
            _record = updated;
        }
        PersistRecord();
    }

    public async Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default)
    {
        if (_completion is not null)
            return await _completion.WaitAsync(ct).ConfigureAwait(false);

        // An adopted session has no completion task in this process; wait by observing the pid.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Refresh();
            if (HasExited)
            {
                var endedAt = _record.EndedAt ?? DateTimeOffset.UtcNow;
                return new ProcessSessionResult(
                    Started: _record.ProcessId is not null,
                    Successful: _record.ExitCode == 0,
                    ExitCode: _record.ExitCode,
                    Error: _record.Error,
                    Duration: endedAt - _record.StartedAt);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_adopted)
        {
            await StopAdoptedAsync(ct).ConfigureAwait(false);
            return;
        }

        if (_completion is null || _completion.IsCompleted)
            return;
        lock (_gate)
            _stopRequested = true;
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It exited between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The process is already gone or not ours; waiting below still gives one outcome.
        }
        await _completion.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> ReadOutputAsync(
        int maxChars = 64 * 1024, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);
        ct.ThrowIfCancellationRequested();
        if (!_adopted)
        {
            lock (_gate)
            {
                if (_tail.Length > 0)
                {
                    var start = Math.Max(0, _tail.Length - maxChars);
                    return _tail.ToString(start, _tail.Length - start);
                }
            }

            if (_log is not null)
                await FlushLogAsync(ct).ConfigureAwait(false);
        }

        // The process may have written nothing yet; the captured file is still the durable copy.
        // A concurrently draining writer can briefly hold the file, so a transient failure yields
        // the empty tail rather than failing a status/log read.
        try
        {
            await using var stream = new FileStream(
                _logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            var take = (int)Math.Min(length, maxChars);
            if (take == 0)
                return string.Empty;
            stream.Seek(-take, SeekOrigin.End);
            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    public ManagedProcessStatus Status() => new(
        Id,
        _record.ProcessId,
        string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal),
        _record.ExitCode,
        _logPath,
        _record.StartedAt,
        _record.Error,
        _record.ProcessStartedAt);

    public async ValueTask DisposeAsync(bool stop)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (stop && _completion is { IsCompleted: false })
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        if (_completion is { IsCompleted: false })
        {
            // Deliberately leave a running child and its pumps alive; the completion continuation
            // closes the log once the child exits.
            _ = CloseWhenCompleteAsync(_completion);
            return;
        }
        await CloseResourcesAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => DisposeAsync(!_leaveRunningOnDispose);

    public void DisposeResources() => CloseResources();

    private async Task CloseWhenCompleteAsync(Task<ProcessSessionResult> completion)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Completion never throws in normal operation; a broken pipe still closes resources.
        }
        await CloseResourcesAsync().ConfigureAwait(false);
    }

    private async Task CloseResourcesAsync()
    {
        if (_completion is { IsCompleted: true })
            await DrainOutputAsync().ConfigureAwait(false);
        CloseResources();
    }

    private async Task DrainOutputAsync()
    {
        try
        {
            await Task.WhenAll(_stdout, _stderr).WaitAsync(DrainGrace).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A descendant inherited the pipes and may outlive the direct child. Keep the
            // completed session result instead of waiting forever for EOF.
            Observe(_stdout);
            Observe(_stderr);
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException)
        {
            Observe(_stdout);
            Observe(_stderr);
        }
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted
                | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private void CloseResources()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        _logGate.Wait();
        try
        {
            try
            {
                _log?.Dispose();
            }
            catch (IOException)
            {
            }
            _log = null;
        }
        finally
        {
            _logGate.Release();
        }
        _process?.Dispose();
        _process = null;
    }

    private void FailStart(string error)
    {
        _record = _record with
        {
            State = LocalProcessSessions.FailedState,
            Error = error,
            EndedAt = DateTimeOffset.UtcNow,
        };
        PersistRecord();
        _completion = Task.FromResult(new ProcessSessionResult(
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: error,
            Duration: Stopwatch.GetElapsedTime(_startedTick)));
    }

    private async Task<ProcessSessionResult> CompleteAsync()
    {
        try
        {
            await _process!.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            // A writer blocked on a full pipe completes once the child exits (broken pipe) or
            // after a normal read; it is never persisted or included in the result.
            await _stdin.ConfigureAwait(false);
            // Drain both pumps before closing the outcome so ReadOutputAsync sees the final tail,
            // but never wait forever on a pipe inherited by a still-running descendant.
            await DrainOutputAsync().ConfigureAwait(false);
            if (_log is not null)
                await FlushLogAsync(CancellationToken.None).ConfigureAwait(false);

            var exitCode = _process.ExitCode;
            var stopped = _stopRequested
                || LocalProcessSessions.TryReadRecord(
                        Path.Combine(_logRoot, Id + ".json"), out var durable)
                    && string.Equals(
                        durable.State, LocalProcessSessions.StoppedState, StringComparison.Ordinal)
                    && durable.ProcessId == _record.ProcessId;
            var state = stopped
                ? LocalProcessSessions.StoppedState
                : exitCode == 0
                    ? LocalProcessSessions.ExitedState
                    : LocalProcessSessions.FailedState;
            _record = _record with
            {
                State = state,
                ExitCode = exitCode,
                Error = stopped ? null : exitCode == 0 ? null : $"process exited with code {exitCode}",
                EndedAt = DateTimeOffset.UtcNow,
            };
            PersistRecord();
            return new ProcessSessionResult(
                Started: true,
                Successful: exitCode == 0 && !stopped,
                ExitCode: exitCode,
                Error: _record.Error,
                Duration: Stopwatch.GetElapsedTime(_startedTick));
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            _record = _record with
            {
                State = LocalProcessSessions.FailedState,
                Error = Censor(error.Message),
                EndedAt = DateTimeOffset.UtcNow,
            };
            PersistRecord();
            return new ProcessSessionResult(
                Started: true,
                Successful: false,
                ExitCode: null,
                Error: _record.Error,
                Duration: Stopwatch.GetElapsedTime(_startedTick));
        }
    }

    private async Task StopAdoptedAsync(CancellationToken ct)
    {
        Refresh();
        if (!string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal))
            return;
        if (_record.ProcessId is not { } pid)
            return;

        try
        {
            using var process = Process.GetProcessById(pid);
            // A reused pid is not the process this record names. Compare the recorded start time
            // before any kill so an unrelated process that inherited the number is never touched;
            // an unreadable or missing start time is not a match, so it is not killed either.
            if (process.HasExited
                || _record.ProcessStartedAt is not { } expected
                || TryStartTime(process) is not { } actual
                || (actual - expected).Duration() > StartTimeTolerance)
                return;
            _stopRequested = true;
            process.Kill(entireProcessTree: true);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (!process.HasExited && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // The process is already gone.
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }

        var endedAt = DateTimeOffset.UtcNow;
        var updated = _record with
        {
            State = LocalProcessSessions.StoppedState,
            Error = null,
            EndedAt = endedAt,
        };
        lock (_gate)
        {
            if (!string.Equals(_record.State, LocalProcessSessions.RunningState, StringComparison.Ordinal))
                return;
            _record = updated;
        }
        PersistRecord();
    }

    private async Task PumpAsync(StreamReader reader)
    {
        // One redactor per stream: stdout and stderr are separate pipes, so a literal can never
        // span the two; the carried suffix only needs to bridge reads of this one stream.
        var redactor = new Re.Kernel.OutputRedactor(_spec?.Censor);
        var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None)
                .ConfigureAwait(false);
            if (read == 0)
                break;
            await WriteOutputAsync(redactor.Feed(new string(buffer, 0, read)))
                .ConfigureAwait(false);
        }
        await WriteOutputAsync(redactor.Flush()).ConfigureAwait(false);
    }

    private async Task WriteOutputAsync(string text)
    {
        if (text.Length == 0)
            return;
        lock (_gate)
        {
            _tail.Append(text);
            if (_tail.Length > OutputLimit)
                _tail.Remove(0, _tail.Length - OutputLimit);
        }
        if (_log is not null)
        {
            // stdout and stderr are pumped concurrently through one writer; StreamWriter permits
            // only one pending async write, so the two streams take turns.
            await _logGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_log is not null)
                {
                    await _log.WriteAsync(text.AsMemory(), CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                _logGate.Release();
            }
        }
    }

    private async Task FlushLogAsync(CancellationToken ct)
    {
        if (_log is null)
            return;
        await _logGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_log is not null)
                await _log.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _logGate.Release();
        }
    }

    private string Censor(string value) =>
        Re.Kernel.OutputRedactor.Redact(value, _spec?.Censor);

    private void PersistRecord() => _persist(_record);

    private static bool IsAlive(int? pid, DateTimeOffset? startedAt)
    {
        if (pid is not { } value)
            return false;
        try
        {
            using var process = Process.GetProcessById(value);
            if (process.HasExited)
                return false;
            return StartTimeMatches(process, startedAt);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool StartTimeMatches(Process process, DateTimeOffset? expected)
    {
        if (expected is null || TryStartTime(process) is not { } actual)
            return false;
        return (actual - expected.Value).Duration() <= StartTimeTolerance;
    }

    private static DateTimeOffset? TryStartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime.ToUniversalTime());
        }
        catch (Exception exception) when (exception is
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
