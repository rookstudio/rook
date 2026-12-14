using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Re.GameKit;

namespace Re.Application.Operations;

/// <summary>A command could not be spawned at all; the caller reports this as unavailable rather than
/// as a failed command result.</summary>
public sealed class CommandStartException : Exception
{
    /// <summary>Creates the refusal for an executable and argv.</summary>
    public CommandStartException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The bounded set of live command sessions is full. Mirrors the historical gRPC limit so a
/// surface keeps seeing the same refusal.</summary>
public sealed class CommandLimitExceededException : Exception
{
    /// <summary>Creates the refusal for <paramref name="limit"/> live sessions.</summary>
    public CommandLimitExceededException(int limit)
        : base($"the daemon allows at most {limit} live operations")
    {
        Limit = limit;
    }

    /// <summary>The configured live-session limit.</summary>
    public int Limit { get; }
}

/// <summary>A one-shot command exceeded its wall clock; the child is already killed.</summary>
public sealed class CommandDeadlineException : Exception
{
    /// <summary>Creates the refusal naming the elapsed limit.</summary>
    public CommandDeadlineException(string message)
        : base(message)
    {
    }
}

/// <summary>Why a child stopped before exiting on its own.</summary>
internal enum CommandStop
{
    None,
    Cancelled,
    TimedOut,
}

/// <summary>The captured result of one one-shot invocation, before envelope parsing.</summary>
internal sealed record CommandOutcome(
    string Stdout, string Stderr, int ExitCode, CommandStop Stop);

/// <summary>A point-in-time view of one hosted command session.</summary>
public sealed record CommandSessionSnapshot(
    string OperationId,
    string Label,
    OperationStatus Status,
    double Fraction,
    string? Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Executes product commands and hosts the long-running ones. This is the daemon's only
/// command execution path: it spawns <c>rl --json --no-color &lt;argv&gt;</c> with piped stdin, stdout
/// and stderr, parses the machine stream the core writes to stderr, and publishes every frame to
/// <see cref="OperationEventHub"/> so a watcher can replay and tail. One bounded set of live
/// sessions (mirroring the historical gRPC cap) and one wall clock per session are the only limits;
/// operations are deliberately as permissive as they were before.</summary>
public sealed class CommandSessionHost : IAsyncDisposable
{
    /// <summary>Live sessions allowed at once; the next start is refused.</summary>
    public const int MaxLiveSessions = 8;

    /// <summary>Finished sessions kept listable and attachable, matching the desktop's retention.
    /// Running sessions never fall under this bound.</summary>
    private const int CompletedRetention = 32;
    private const int StdoutCapBytes = 4 * 1024 * 1024;
    private const int StderrCapBytes = 1024 * 1024;
    private static readonly TimeSpan EventStartDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    private readonly string _executable;
    private readonly OperationEventHub _events;
    private readonly int _maxLive;
    private readonly string? _workingDirectory;
    private readonly ICommandHistoryStore? _historyStore;
    private readonly ICommandOperationLedger? _ledger;
    private readonly object _gate = new();
    private readonly Dictionary<string, CommandSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommandSessionSnapshot> _history = new(StringComparer.Ordinal);
    private int _oneShot;
    private int _ledgerWrites;

    /// <summary>Creates a host that runs <paramref name="executable"/> and publishes to
    /// <paramref name="events"/>. <paramref name="maxLive"/> bounds concurrent sessions. A history
    /// store, when given, receives every terminal session and is read back by
    /// <see cref="RestoreHistoryAsync"/>.</summary>
    public CommandSessionHost(
        string executable,
        OperationEventHub events,
        int maxLive = MaxLiveSessions,
        string? workingDirectory = null,
        ICommandHistoryStore? history = null)
        : this(executable, events, maxLive, workingDirectory, history, ledger: null)
    {
    }

    /// <summary>Creates the daemon's host with an in-flight ledger, so a crash leaves a row recovery
    /// can surface instead of an acknowledged operation silently vanishing. Internal: the daemon
    /// composition root is a friend of this assembly, and the public surface stays the host a GUI
    /// constructs.</summary>
    internal static CommandSessionHost WithLedger(
        string executable,
        OperationEventHub events,
        ICommandHistoryStore? history = null,
        ICommandOperationLedger? ledger = null) =>
        new(
            executable,
            events,
            MaxLiveSessions,
            workingDirectory: null,
            history: history,
            ledger: ledger);

    private CommandSessionHost(
        string executable,
        OperationEventHub events,
        int maxLive,
        string? workingDirectory,
        ICommandHistoryStore? history,
        ICommandOperationLedger? ledger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLive, 1);
        _executable = executable;
        _events = events;
        _maxLive = maxLive;
        _workingDirectory = workingDirectory;
        _historyStore = history;
        _ledger = ledger;
    }

    /// <summary>Snapshots every command session this daemon has hosted, running or ended, plus the
    /// terminal records restored from durable history.</summary>
    public IReadOnlyList<CommandSessionSnapshot> List()
    {
        lock (_gate)
        {
            var live = _sessions.Values
                .Select(session => session.Snapshot())
                .ToDictionary(snapshot => snapshot.OperationId, StringComparer.Ordinal);
            foreach (var (id, snapshot) in _history)
                live.TryAdd(id, snapshot);
            return live.Values.ToArray();
        }
    }

    /// <summary>Whether one command operation id is hosted or retained in durable history.</summary>
    public bool Contains(string operationId)
    {
        lock (_gate)
            return _sessions.ContainsKey(operationId) || _history.ContainsKey(operationId);
    }

    /// <summary>A point-in-time snapshot of one session, or null for an unknown id.</summary>
    public CommandSessionSnapshot? Snapshot(string operationId)
    {
        lock (_gate)
            return _sessions.TryGetValue(operationId, out var session)
                ? session.Snapshot()
                : _history.GetValueOrDefault(operationId);
    }

    /// <summary>Whether one hosted session already reached its terminal. Unknown and restored ids
    /// read as finished so a caller never waits on work that does not exist.</summary>
    public bool IsFinished(string operationId)
    {
        lock (_gate)
            return !_sessions.TryGetValue(operationId, out var session) || session.IsFinished;
    }

    /// <summary>Starts one live command session under <paramref name="operationId"/>. The process is
    /// spawned before this returns, so a spawn failure is reported to the caller instead of becoming
    /// a silent finished operation.</summary>
    public string Start(string operationId, IReadOnlyList<string> argv, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(argv);
        if (argv.Count == 0)
            throw new ArgumentException("a command argv is required", nameof(argv));

        var label = $"rl {string.Join(' ', argv)}";
        CommandSession? session = null;
        lock (_gate)
        {
            if (_sessions.TryGetValue(operationId, out var existing) && !existing.IsFinished)
                return operationId;
            var live = _sessions.Values.Count(candidate => !candidate.IsFinished);
            if (live >= _maxLive)
                throw new CommandLimitExceededException(_maxLive);
            // A finished session id may be started again through a direct protocol client;
            // reopening keeps its new frames publishable while the sequence stays monotonic.
            _events.Reopen(operationId);
            session = new CommandSession(
                operationId,
                label,
                argv,
                _events,
                _executable,
                _workingDirectory,
                timeout,
                _ledger,
                TrackLedgerAsync,
                () =>
                {
                    if (session is not null)
                        RecordHistory(session);
                    PruneFinished();
                });
            _sessions[operationId] = session;
        }

        try
        {
            session!.Start();
        }
        catch (CommandStartException)
        {
            lock (_gate)
                _sessions.Remove(operationId);
            throw;
        }
        return operationId;
    }

    /// <summary>Runs one command to completion and returns its captured output. This is the
    /// <c>RunCommand</c> path: no operation is hosted, no event is published, and the child's stdin is
    /// closed immediately. If <paramref name="ct"/> trips, or the wall clock expires, the child is
    /// killed before the exception leaves this method.</summary>
    internal async Task<CommandOutcome> RunAsync(
        IReadOnlyList<string> argv, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(argv);
        if (argv.Count == 0)
            throw new ArgumentException("a command argv is required", nameof(argv));

        Interlocked.Increment(ref _oneShot);
        try
        {
            await using var process = CommandProcess.Start(
                _executable, argv, _workingDirectory, interactive: false);
            var outcome = await process.WaitAsync(timeout, onLine: null, ct).ConfigureAwait(false);
            if (outcome.Stop == CommandStop.TimedOut)
                throw new CommandDeadlineException("the launcher core did not answer in time");
            ct.ThrowIfCancellationRequested();
            return outcome;
        }
        finally
        {
            Interlocked.Decrement(ref _oneShot);
        }
    }

    /// <summary>Requests cancellation of one session; false when it is unknown or already ended.</summary>
    public bool Cancel(string operationId)
    {
        lock (_gate)
            return _sessions.TryGetValue(operationId, out var session) && session.Cancel();
    }

    /// <summary>Delivers one prompt answer to a session. A stale prompt id or an ended session is
    /// refused rather than written to a child that is no longer asking.</summary>
    public async Task<bool> AnswerAsync(
        string operationId, PromptAnswer answer, CancellationToken ct)
    {
        CommandSession? session;
        lock (_gate)
            _sessions.TryGetValue(operationId, out session);
        return session is not null && await session.AnswerAsync(answer, ct).ConfigureAwait(false);
    }

    /// <summary>Cancels every live session as an interrupted operation and gives the children a
    /// bounded chance to exit. Called when the daemon stops so no child outlives the ledger that
    /// describes it, and so the terminal rows are deleted rather than reported as a crash next
    /// start.</summary>
    public async Task ShutdownAsync()
    {
        CommandSession[] live;
        lock (_gate)
            live = _sessions.Values.Where(session => !session.IsFinished).ToArray();
        foreach (var session in live)
            session.Interrupt();
        var deadline = DateTimeOffset.UtcNow + ShutdownGrace;
        while (DateTimeOffset.UtcNow < deadline)
        {
            lock (_gate)
                if (Volatile.Read(ref _ledgerWrites) == 0
                    && !_sessions.Values.Any(session => !session.IsFinished))
                    return;
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until no live command session remains, without interrupting any child. True
    /// when the ledger is idle; false when <paramref name="timeout"/> expires with work still
    /// running. Used by a reloading daemon to hand its sessions over rather than kill them.</summary>
    public async Task<bool> WaitForIdleAsync(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            lock (_gate)
                if (Volatile.Read(ref _oneShot) == 0
                    && Volatile.Read(ref _ledgerWrites) == 0
                    && !_sessions.Values.Any(session => !session.IsFinished))
                {
                    return true;
                }
            if (DateTimeOffset.UtcNow >= deadline)
                return false;
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    /// <summary>Stops every live child without publishing a terminal frame; used only when the
    /// process is tearing down. A running session is abandoned, which leaves its in-flight ledger row
    /// for the next daemon to recover rather than inventing a clean terminal.</summary>
    public ValueTask DisposeAsync()
    {
        CommandSession[] live;
        lock (_gate)
            live = _sessions.Values.ToArray();
        foreach (var session in live)
            session.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>One answer a surface sends to a prompt.</summary>
    public sealed record PromptAnswer(
        string PromptId, bool Confirmed, string Text, bool HasSelection, int SelectedIndex);

    /// <summary>Drops the oldest finished sessions above the retention bound. Running sessions and
    /// their slots are never touched.</summary>
    /// <summary>Loads the durable terminal history into the list and replays each record's frames
    /// into the event hub, so a GUI that reconnects after a restart can still list and attach old
    /// work. A live session with the same id wins; history never overwrites current work.</summary>
    public async Task RestoreHistoryAsync(CancellationToken ct)
    {
        if (_historyStore is null)
            return;
        var entries = await _historyStore.LoadAsync(ct).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            lock (_gate)
            {
                if (_sessions.ContainsKey(entry.OperationId) || _history.ContainsKey(entry.OperationId))
                    continue;
                _history[entry.OperationId] = new CommandSessionSnapshot(
                    entry.OperationId,
                    entry.Title,
                    entry.Status,
                    0,
                    null,
                    entry.StartedAt,
                    entry.CompletedAt);
            }

            _events.Open(entry.OperationId);
            var hasFinished = false;
            foreach (var frame in entry.Frames)
            {
                hasFinished |= frame.Type == DaemonFrame.FinishedKind;
                _events.Publish(
                    entry.OperationId,
                    frame with { OperationId = entry.OperationId },
                    retain: true);
            }
            if (!hasFinished)
            {
                _events.Publish(
                    entry.OperationId,
                    new DaemonFrame(
                        DaemonFrame.FinishedKind,
                        Status: OperationEventHub.StatusText(entry.Status),
                        ErrorText: entry.Error,
                        ExitCode: entry.ExitCode),
                    retain: true);
            }
        }
    }

    /// <summary>Inserts a terminal command snapshot a restart recovered from the ledger, so an
    /// acknowledged session a crash interrupted still lists and attaches instead of vanishing. The
    /// interruption note rides in the stage. A live session or restored terminal history under the
    /// same id wins, so a command that actually completed is never resurrected as unfinished.</summary>
    internal void Seed(CommandSessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (_sessions.ContainsKey(snapshot.OperationId)
                || _history.ContainsKey(snapshot.OperationId))
                return;
            _history[snapshot.OperationId] = snapshot;
        }

        _events.Open(snapshot.OperationId);
        _events.Publish(
            snapshot.OperationId,
            new DaemonFrame(
                DaemonFrame.FinishedKind,
                Status: OperationEventHub.StatusText(snapshot.Status),
                ErrorText: snapshot.Stage,
                ExitCode: snapshot.Status == OperationStatus.Succeeded ? 0 : 1),
            retain: true);
    }

    /// <summary>Writes one terminal session to the durable store without delaying its completion.
    /// A history failure is observability debt, not a reason to turn a finished command into a
    /// failure.</summary>
    private void RecordHistory(CommandSession session)
    {
        var store = _historyStore;
        if (store is null)
            return;
        var entry = session.HistoryEntry();
        _ = SaveHistoryAsync(store, entry);
    }

    /// <summary>Runs one fire-and-forget ledger write while making the write part of the host's idle
    /// contract, so a reload drain or a test never observes the session history settled before the
    /// in-flight row it replaces. A failed write costs at most one redundant recovery pass.</summary>
    private Task TrackLedgerAsync(Func<Task> write)
    {
        Interlocked.Increment(ref _ledgerWrites);
        return TrackedAsync();

        async Task TrackedAsync()
        {
            try
            {
                await write().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"command ledger write failed: {exception.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref _ledgerWrites);
            }
        }
    }

    private static async Task SaveHistoryAsync(
        ICommandHistoryStore store, CommandHistoryEntry entry)
    {
        try
        {
            await store.SaveAsync(entry, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"command history write failed for '{entry.OperationId}': {exception.Message}");
        }
    }

    private void PruneFinished()
    {
        lock (_gate)
        {
            var finished = _sessions.Values
                .Where(session => session.IsFinished)
                .OrderBy(session => session.Snapshot().CompletedAt ?? DateTimeOffset.MinValue)
                .ToArray();
            foreach (var session in finished.Take(Math.Max(0, finished.Length - CompletedRetention)))
                _sessions.Remove(session.Snapshot().OperationId);
        }
    }

    /// <summary>Parses one prompt frame from the core's machine stream; null for any other line.</summary>
    internal static DaemonPrompt? ParsePrompt(string line)
    {
        if (!line.StartsWith('{'))
            return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "prompt")
                return null;
            var id = Text(root, "id");
            var kind = Text(root, "kind");
            if (string.IsNullOrEmpty(id) || kind is not ("confirm" or "ask" or "secret" or "select" or "show"))
                return null;
            var requiresAnswer = Boolean(root, "requiresAnswer") ?? kind != "show";
            var label = Text(root, "label");
            if (string.IsNullOrEmpty(label))
                label = Text(root, "title");
            return new DaemonPrompt(
                id,
                kind,
                label,
                Text(root, "defaultText"),
                Boolean(root, "defaultConfirmed") ?? false,
                Strings(root, "options"),
                Integer(root, "defaultIndex"),
                Strings(root, "lines"),
                requiresAnswer);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Parses one structured log frame from the core's machine stream into the same log
    /// frame shape a raw stderr line becomes; null for any other line.</summary>
    internal static DaemonFrame? ParseLog(string line)
    {
        if (!LogStream.TryParse(line, out var level, out var message))
            return null;
        return new DaemonFrame(
            DaemonFrame.LogKind,
            Level: LogStream.Name(level),
            Message: message);
    }

    /// <summary>Parses one progress frame from the core's machine stream; null for any other
    /// line.</summary>
    internal static DaemonCommandProgress? ParseProgress(string line)
    {
        if (!line.StartsWith('{'))
            return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "progress")
                return null;
            return new DaemonCommandProgress(
                Text(root, "stageKey"),
                Text(root, "stage"),
                Math.Clamp(Number(root, "fraction"), 0, 1),
                Long(root, "completedFiles"),
                Long(root, "totalFiles"),
                Long(root, "completedBytes"),
                Long(root, "totalBytes"),
                Text(root, "currentItem"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Renders a wall clock the way the desktop's failure message always has.</summary>
    internal static string DescribeDuration(TimeSpan duration)
    {
        if (duration.TotalSeconds >= 60 && duration.TotalSeconds % 60 == 0)
            return $"{duration.TotalMinutes:0} minute";
        if (duration.TotalSeconds >= 1)
            return $"{duration.TotalSeconds:0} second";
        return $"{duration.TotalMilliseconds:0} millisecond";
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool? Boolean(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private static double Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number)
            ? number
            : 0;

    private static long Long(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number)
            ? number
            : 0;

    private static int Integer(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;

    private static IReadOnlyList<string> Strings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<string>();
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
                result.Add(item.GetString() ?? string.Empty);
        return result;
    }

    private sealed class CommandSession : IDisposable
    {
        private const int MaxHistoryFrames = 128;

        private readonly string _id;
        private readonly string _label;
        private readonly IReadOnlyList<string> _argv;
        private readonly OperationEventHub _events;
        private readonly string _executable;
        private readonly string? _workingDirectory;
        private readonly TimeSpan _timeout;
        private readonly ICommandOperationLedger? _ledger;
        private readonly Func<Func<Task>, Task> _trackLedger;
        private readonly Action _onFinished;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancel = new();
        private CommandProcess? _process;
        private Task? _ledgerStarted;
        private bool _abandoned;
        private OperationStatus _status = OperationStatus.Running;
        private double _fraction;
        private string? _stage;
        private DateTimeOffset? _completedAt;
        private string? _pendingPrompt;
        private StopRequest _requested;
        private string _error = string.Empty;
        private int _exitCode;
        private readonly List<DaemonFrame> _frames = [];

        public CommandSession(
            string id,
            string label,
            IReadOnlyList<string> argv,
            OperationEventHub events,
            string executable,
            string? workingDirectory,
            TimeSpan timeout,
            ICommandOperationLedger? ledger,
            Func<Func<Task>, Task> trackLedger,
            Action onFinished)
        {
            _id = id;
            _label = label;
            _argv = argv;
            _events = events;
            _executable = executable;
            _workingDirectory = workingDirectory;
            _timeout = timeout;
            _ledger = ledger;
            _trackLedger = trackLedger;
            _onFinished = onFinished;
            StartedAt = DateTimeOffset.UtcNow;
        }

        public DateTimeOffset StartedAt { get; }

        public bool IsFinished
        {
            get
            {
                lock (_gate)
                    return _abandoned || _status is not OperationStatus.Running;
            }
        }

        /// <summary>The terminal record a history store keeps, including the bounded frames a later
        /// attach replays.</summary>
        public CommandHistoryEntry HistoryEntry()
        {
            lock (_gate)
                return new CommandHistoryEntry(
                    _id,
                    _label,
                    _status,
                    StartedAt,
                    _completedAt,
                    _error,
                    _exitCode,
                    _frames.ToArray());
        }

        /// <summary>Publishes one frame and retains a bounded copy for the durable history. The
        /// retained copy is unstamped; the hub owns sequence assignment and the restore path stamps
        /// the operation id again.</summary>
        private void Publish(DaemonFrame frame)
        {
            lock (_gate)
            {
                if (_frames.Count == MaxHistoryFrames)
                    _frames.RemoveAt(0);
                _frames.Add(frame);
            }
            _events.Publish(_id, frame);
        }

        public CommandSessionSnapshot Snapshot()
        {
            lock (_gate)
                return new CommandSessionSnapshot(
                    _id, _label, _status, _fraction, _stage, StartedAt, _completedAt);
        }

        public void Start()
        {
            // Spawn before returning so a bad executable is an unavailable start, not a hosted
            // operation that fails a moment later.
            _process = CommandProcess.Start(
                _executable, _argv, _workingDirectory, interactive: true);
            // The row is written before the run task publishes anything, and the terminal cleanup
            // awaits this task, so a restart never finds a delete that overtook its start.
            if (_ledger is { } ledger)
                _ledgerStarted = _trackLedger(
                    () => ledger.RecordCommandStartedAsync(
                        _id, _label, StartedAt, CancellationToken.None));
            _ = Task.Run(RunAsync);
        }

        public bool Cancel()
        {
            lock (_gate)
            {
                if (_status is not OperationStatus.Running)
                    return false;
                _requested = StopRequest.Cancelled;
            }
            Stop();
            return true;
        }

        public void Interrupt()
        {
            lock (_gate)
            {
                if (_status is not OperationStatus.Running)
                    return;
                _requested = StopRequest.Interrupted;
            }
            Stop();
        }

        public async Task<bool> AnswerAsync(PromptAnswer answer, CancellationToken ct)
        {
            CommandProcess? process;
            lock (_gate)
            {
                if (_status is not OperationStatus.Running)
                    return false;
                if (_pendingPrompt is null || _pendingPrompt != answer.PromptId)
                    return false;
                process = _process;
            }
            if (process is null)
                return false;
            var frame = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["type"] = "promptAnswer",
                ["id"] = answer.PromptId,
                ["confirmed"] = answer.Confirmed,
                ["text"] = answer.Text,
                ["hasSelection"] = answer.HasSelection,
                ["selectedIndex"] = answer.SelectedIndex,
            });
            if (!await process.WriteLineAsync(frame, ct).ConfigureAwait(false))
                return false;
            lock (_gate)
            {
                if (_pendingPrompt == answer.PromptId)
                    _pendingPrompt = null;
            }
            return true;
        }

        public void Dispose()
        {
            // A host dropped while the child still runs abandons the session: kill the child and
            // suppress the terminal so the in-flight ledger row survives for the next daemon, exactly
            // as a crash would leave it. A session already at a terminal keeps that terminal.
            lock (_gate)
            {
                if (_status is OperationStatus.Running)
                    _abandoned = true;
            }
            _process?.Kill();
            _process?.Dispose();
        }

        private void Stop()
        {
            try
            {
                _cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The session already reached its terminal and disposed the token.
            }
            _process?.Kill();
        }

        private async Task RunAsync()
        {
            // The caller receives the operation id from the start acknowledgement only after this
            // task is scheduled. Let that round trip finish so the surface can associate the stream.
            await Task.Delay(EventStartDelay).ConfigureAwait(false);
            Publish( new DaemonFrame(
                DaemonFrame.LogKind, Level: "info", Message: $"Running {_label}"));

            CommandOutcome outcome;
            try
            {
                outcome = await _process!
                    .WaitAsync(_timeout, HandleLine, _cancel.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                PublishFinished(OperationStatus.Failed, exception.Message, 1);
                return;
            }

            if (outcome.Stop != CommandStop.None)
            {
                // The request that tripped the wait wins over the wall clock, matching the
                // historical select order.
                if (_requested == StopRequest.Interrupted)
                    PublishFinished(
                        OperationStatus.Failed,
                        "The daemon shut down before the operation finished.",
                        1);
                else if (_requested == StopRequest.Cancelled)
                    PublishFinished(OperationStatus.Canceled, "Cancelled by the person.", 1);
                else
                    PublishFinished(
                        OperationStatus.Failed,
                        $"The command exceeded the {DescribeDuration(_timeout)} limit.",
                        1);
                return;
            }

            var result = CommandEnvelope.Parse(outcome.Stdout, outcome.Stderr, outcome.ExitCode);
            Publish( new DaemonFrame(DaemonFrame.ResultKind, Command: result));
            PublishFinished(
                result.Succeeded ? OperationStatus.Succeeded : OperationStatus.Failed,
                result.Error,
                result.Succeeded ? 0 : result.ExitCode);
        }

        private void HandleLine(string line)
        {
            if (ParsePrompt(line) is { } prompt)
            {
                if (prompt.RequiresAnswer)
                {
                    lock (_gate)
                        _pendingPrompt = prompt.PromptId;
                }
                Publish( new DaemonFrame(DaemonFrame.PromptKind, Prompt: prompt));
                return;
            }
            if (ParseLog(line) is { } log)
            {
                Publish(log);
                return;
            }
            if (ParseProgress(line) is { } progress)
            {
                lock (_gate)
                {
                    _fraction = progress.Fraction;
                    _stage = progress.Stage;
                }
                Publish( new DaemonFrame(
                    DaemonFrame.ProgressKind, CommandProgress: progress));
                return;
            }
            if (string.IsNullOrWhiteSpace(line))
                return;
            Publish( new DaemonFrame(
                DaemonFrame.LogKind, Level: "info", Message: line));
        }

        private void PublishFinished(OperationStatus status, string error, int exitCode)
        {
            // The terminal frame and the terminal status travel under one lock: a list racing the
            // finish can never report "running" after the stream said otherwise, and a reused id
            // cannot restart before the old run's end is in the ledger.
            lock (_gate)
            {
                if (_abandoned || _status is not OperationStatus.Running)
                    return;
                _status = status;
                _completedAt = DateTimeOffset.UtcNow;
                _error = error;
                _exitCode = exitCode;
                _pendingPrompt = null;
                Publish( new DaemonFrame(
                    DaemonFrame.FinishedKind,
                    Status: OperationEventHub.StatusText(status),
                    ErrorText: error,
                    ExitCode: exitCode));
            }
            Dispose();
            _onFinished();
            // A reached terminal — success, failure or cancellation — is a clean end. Delete the
            // in-flight row only after its start write landed, so the delete can never overtake it
            // and strand a row that recovery would report as interrupted.
            if (_ledgerStarted is { } started && _ledger is { } ledger)
                _ = _trackLedger(async () =>
                {
                    await started.ConfigureAwait(false);
                    await ledger.RecordEndedAsync(_id, CancellationToken.None)
                        .ConfigureAwait(false);
                });
        }

        private enum StopRequest
        {
            None,
            Cancelled,
            Interrupted,
        }
    }

    /// <summary>One spawned child with piped standard input, output and error. Standard output is
    /// kept as a bounded byte tail and standard error as a bounded line tail, so a chatty command
    /// cannot grow the daemon without bound while the newest output still survives.</summary>
    private sealed class CommandProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter? _stdin;
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        private CommandProcess(Process process, StreamWriter? stdin)
        {
            _process = process;
            _stdin = stdin;
        }

        public static CommandProcess Start(
            string executable,
            IReadOnlyList<string> argv,
            string? workingDirectory,
            bool interactive)
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            // The core owns its contract: the daemon supplies the machine flags, exactly as the
            // gRPC surface always has.
            start.ArgumentList.Add("--json");
            start.ArgumentList.Add("--no-color");
            foreach (var argument in argv)
                start.ArgumentList.Add(argument);
            start.Environment["NO_COLOR"] = "1";
            // An update command must not stop the daemon that is hosting it.
            start.Environment["RL_DAEMON_HOSTED"] = "1";
            if (interactive)
            {
                // Only a hosted session parses the machine stream; a one-shot keeps the core's plain
                // standard error so its refusal text stays what the envelope parser explains.
                start.Environment["RL_PROGRESS_STREAM"] = "1";
                start.Environment["RL_PROMPT_STREAM"] = "1";
                // A hosted long-running command is already the session the daemon owns. One-shot
                // RunCommand children still carry RL_DAEMON_HOSTED for update safety, but must be
                // able to submit work to the daemon (the netplay `--background` path relies on it).
                start.Environment["RL_DAEMON_COMMAND_SESSION"] = "1";
            }
            if (!string.IsNullOrWhiteSpace(workingDirectory))
                start.WorkingDirectory = workingDirectory;
            var process = new Process { StartInfo = start };
            try
            {
                if (!process.Start())
                    throw new CommandStartException(
                        $"cannot run the launcher core at '{executable}'");
            }
            catch (Exception exception) when (
                exception is Win32Exception or InvalidOperationException or IOException)
            {
                process.Dispose();
                throw new CommandStartException(
                    $"cannot run the launcher core at '{executable}': {exception.Message}",
                    exception);
            }

            if (!interactive)
            {
                // A one-shot must see end-of-input immediately; inheriting the daemon's stdin would
                // let a command block on a terminal that is not there.
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The child already closed its end; that is the same end-of-file to it.
                }
                return new CommandProcess(process, stdin: null);
            }

            var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false))
            {
                AutoFlush = true,
            };
            return new CommandProcess(process, writer);
        }

        public void Kill()
        {
            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException
                    or Win32Exception
                    or NotSupportedException
                    or AggregateException)
            {
                // The child raced us to exit, or one descendant could not be killed; there is
                // nothing left for the caller to do but let the wait observe the exit.
            }
        }

        public async Task<bool> WriteLineAsync(string line, CancellationToken ct)
        {
            var writer = _stdin;
            if (writer is null)
                return false;
            try
            {
                await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            try
            {
                await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception exception) when (
                exception is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
            finally
            {
                try
                {
                    _writeGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // The session ended while the answer was in flight.
                }
            }
        }

        public async Task<CommandOutcome> WaitAsync(
            TimeSpan timeout,
            Action<string>? onLine,
            CancellationToken ct)
        {
            var stdoutTask = ReadTailAsync(_process.StandardOutput.BaseStream, StdoutCapBytes);
            var lines = new BoundedLines(StderrCapBytes);
            var stderrTask = ReadBoundedLinesAsync(
                _process.StandardError.BaseStream, lines, onLine);

            using var timer = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            var stop = CommandStop.None;
            try
            {
                await _process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Cancellation wins over the wall clock, matching the historical select order.
                stop = ct.IsCancellationRequested ? CommandStop.Cancelled : CommandStop.TimedOut;
                Kill();
                await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            // Drain what the child wrote before it ended; a grandchild that holds the pipe open must
            // not hold the daemon hostage.
            var all = Task.WhenAll(stdoutTask, stderrTask);
            _ = await Task.WhenAny(all, Task.Delay(DrainGrace)).ConfigureAwait(false);
            var stdout = stdoutTask.IsCompletedSuccessfully
                ? Encoding.UTF8.GetString(await stdoutTask.ConfigureAwait(false))
                : string.Empty;
            return new CommandOutcome(stdout, lines.Joined(), _process.ExitCode, stop);
        }

        public void Dispose()
        {
            try
            {
                _stdin?.Dispose();
            }
            catch (IOException)
            {
                // The pipe was already closed by the child.
            }
            _writeGate.Dispose();
            _process.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private static async Task<byte[]> ReadTailAsync(Stream stream, int limit)
        {
            var tail = new ByteTail(limit);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(
                        buffer.AsMemory(0, 64 * 1024)).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    tail.Append(buffer.AsSpan(0, read));
                }
            }
            catch (IOException)
            {
                // A killed child can break the pipe; whatever was read is still the result.
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            return tail.ToArray();
        }

    }

    /// <summary>Reads stderr lines with a per-line byte bound before decoding. A child that writes
    /// one multi-gigabyte line without a newline must not force the daemon to materialize it;
    /// the line is truncated to the cap and the rest of it is discarded until the newline.</summary>
    internal static async Task ReadBoundedLinesAsync(
        Stream stream,
        BoundedLines lines,
        Action<string>? onLine,
        int maxLineBytes = StderrCapBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineBytes);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var line = new byte[Math.Min(maxLineBytes, 256)];
        var length = 0;
        var discarding = false;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(
                       buffer.AsMemory(0, 64 * 1024)).ConfigureAwait(false)) > 0)
            {
                var span = buffer.AsSpan(0, read);
                while (true)
                {
                    var newline = span.IndexOf((byte)'\n');
                    var segment = newline >= 0 ? span[..newline] : span;
                    if (!discarding)
                    {
                        var room = maxLineBytes - length;
                        if (segment.Length > room)
                        {
                            if (room > 0)
                            {
                                EnsureLineCapacity(ref line, length, length + room, maxLineBytes);
                                segment[..room].CopyTo(line.AsSpan(length));
                                length += room;
                            }
                            discarding = true;
                        }
                        else
                        {
                            EnsureLineCapacity(
                                ref line, length, length + segment.Length, maxLineBytes);
                            segment.CopyTo(line.AsSpan(length));
                            length += segment.Length;
                        }
                    }

                    if (newline < 0)
                        break;

                    Emit();
                    span = span[(newline + 1)..];
                }
            }

            if (length > 0 || discarding)
                Emit();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The pipe closed under us; the lines already read are the captured tail.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        void Emit()
        {
            var text = Encoding.UTF8.GetString(line, 0, length).TrimEnd('\r');
            lines.Push(text);
            onLine?.Invoke(text);
            length = 0;
            discarding = false;
        }
    }

    private static void EnsureLineCapacity(
        ref byte[] line, int length, int required, int maxLineBytes)
    {
        if (line.Length >= required)
            return;

        var next = line.Length;
        while (next < required)
            next = next > maxLineBytes / 2 ? maxLineBytes : next * 2;
        if (next < required)
            next = required;
        var grown = new byte[next];
        line.AsSpan(0, length).CopyTo(grown);
        line = grown;
    }

    /// <summary>A byte tail that keeps only the newest <c>capacity</c> bytes without copying the
    /// whole stream on every chunk. The buffer grows lazily from a small array so a small command
    /// output does not allocate the multi-megabyte cap up front; once it fills it becomes a ring.</summary>
    internal sealed class ByteTail
    {
        private readonly int _capacity;
        private byte[]? _buffer;
        private int _start;
        private int _count;

        public ByteTail(int capacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            _capacity = capacity;
        }

        /// <summary>The currently allocated storage, for tests that pin lazy growth.</summary>
        internal int AllocatedCapacity => _buffer?.Length ?? 0;

        public void Append(ReadOnlySpan<byte> chunk)
        {
            if (chunk.Length == 0 || _capacity == 0)
                return;

            if (chunk.Length >= _capacity)
            {
                var buffer = _buffer;
                if (buffer is null || buffer.Length < _capacity)
                {
                    buffer = new byte[_capacity];
                    _buffer = buffer;
                }
                chunk[^_capacity..].CopyTo(buffer);
                _start = 0;
                _count = _capacity;
                return;
            }

            var total = _count + chunk.Length;
            var storage = _buffer;
            if (storage is null)
            {
                storage = new byte[Math.Min(_capacity, Math.Max(256, chunk.Length))];
                _buffer = storage;
            }
            if (_start == 0 && storage.Length < _capacity && total <= _capacity)
            {
                if (storage.Length < total)
                {
                    var next = storage.Length;
                    while (next < total)
                        next = Math.Min(_capacity, next > _capacity / 2 ? _capacity : next * 2);
                    if (next < total)
                        next = total;
                    var grown = new byte[next];
                    storage.AsSpan(0, _count).CopyTo(grown);
                    storage = grown;
                    _buffer = storage;
                }
                chunk.CopyTo(storage.AsSpan(_count));
                _count = total;
                return;
            }

            if (storage.Length < _capacity)
            {
                var grown = new byte[_capacity];
                storage.AsSpan(0, _count).CopyTo(grown);
                _buffer = grown;
                _start = 0;
            }
            AppendRing(chunk);
        }

        private void AppendRing(ReadOnlySpan<byte> chunk)
        {
            var buffer = _buffer!;
            var overflow = Math.Max(0, _count + chunk.Length - _capacity);
            if (overflow > 0)
            {
                _start = (_start + overflow) % _capacity;
                _count -= overflow;
            }
            var write = (_start + _count) % _capacity;
            var first = Math.Min(chunk.Length, _capacity - write);
            chunk[..first].CopyTo(buffer.AsSpan(write));
            if (first < chunk.Length)
                chunk[first..].CopyTo(buffer);
            _count += chunk.Length;
        }

        public byte[] ToArray()
        {
            if (_count == 0)
                return [];
            var buffer = _buffer!;
            var result = new byte[_count];
            var first = Math.Min(_count, buffer.Length - _start);
            buffer.AsSpan(_start, first).CopyTo(result);
            if (first < _count)
                buffer.AsSpan(0, _count - first).CopyTo(result.AsSpan(first));
            return result;
        }
    }

    /// <summary>The captured standard-error tail: once the byte cap is exceeded the oldest lines are
    /// dropped, so a long run still reports the failure that matters.</summary>
    internal sealed class BoundedLines(int limit)
    {
        private readonly object _gate = new();
        private readonly Queue<string> _lines = new();
        private int _bytes;

        public void Push(string line)
        {
            lock (_gate)
            {
                if (line.Length > limit)
                    line = KeepTail(line, limit);
                _lines.Enqueue(line);
                _bytes += line.Length + 1;
                while (_bytes > limit && _lines.Count > 1)
                    _bytes -= _lines.Dequeue().Length + 1;
                if (_bytes > limit && _lines.Count == 1)
                {
                    var only = KeepTail(_lines.Dequeue(), limit);
                    _lines.Enqueue(only);
                    _bytes = only.Length;
                }
            }
        }

        public string Joined()
        {
            lock (_gate)
                return string.Join('\n', _lines);
        }

        private static string KeepTail(string value, int max)
        {
            if (value.Length <= max)
                return value;
            var start = value.Length - max;
            while (start < value.Length && char.IsLowSurrogate(value[start]))
                start++;
            return value[start..];
        }
    }
}
