using System.Threading.Channels;

namespace Re.Application.Operations;

/// <summary>A durable, surface-neutral view of one operation the daemon is hosting.</summary>
public sealed record OperationSessionSnapshot(
    string OperationId,
    string Title,
    OperationStatus Status,
    double Fraction,
    string? Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>The handle returned by a submit: the operation id, whether the submit found work already
/// in flight rather than starting it, and a task that completes when the operation reaches its
/// terminal.</summary>
public sealed record OperationTicket(
    string OperationId, bool AlreadyRunning, Task<OperationTerminal> Completion);

/// <summary>Hosts long operations so their progress outlives any one attached client. Work runs once
/// per operation id; every snapshot it reports is retained in a bounded history and fanned out to
/// live subscribers, so a late attacher replays the history and then tails the live remainder until
/// the operation ends. This is the surface-neutral core behind "re-attach a live view".</summary>
public sealed class OperationSessionHost
{
    private readonly int _historyLimit;
    private readonly IOperationLedger? _ledger;
    private readonly OperationEventHub? _events;
    private readonly object _gate = new();
    private readonly Dictionary<string, OperationSession> _sessions = new(StringComparer.Ordinal);

    /// <summary>Creates a host retaining at most <paramref name="historyLimit"/> snapshots per
    /// operation, so an operation that reports for hours cannot grow without bound. A ledger, when
    /// given, is threaded into every started session so its in-flight row survives a daemon crash.
    /// An event hub, when given, receives every snapshot so one ledger can serve both kernel and
    /// command operations.</summary>
    public OperationSessionHost(
        int historyLimit = 512,
        IOperationLedger? ledger = null,
        OperationEventHub? events = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        _historyLimit = historyLimit;
        _ledger = ledger;
        _events = events;
    }

    /// <summary>Starts one operation under a stable id, or returns the running one unchanged. The
    /// delegate receives the progress sink every attached view observes; its returned terminal is
    /// authoritative when the work published no terminal snapshot itself.</summary>
    public OperationTicket Submit(
        string operationId,
        string title,
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationTerminal>> run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(run);
        lock (_gate)
        {
            if (_sessions.TryGetValue(operationId, out var existing) && !existing.IsFinished)
                return existing.Ticket(alreadyRunning: true);
            // A finished id is not a reason to skip new work: install, repair and launch
            // deliberately reuse stable ids, and a user must be able to run them again.
            // A stable id (install, repair, probe) is deliberately reusable after it finishes. Its
            // old event channel is closed, so reopen it before the new run publishes.
            _events?.Reopen(operationId);
            var session = new OperationSession(
                operationId, title, _historyLimit, _ledger, observer: Observer);
            _sessions[operationId] = session;
            session.Start(run);
            return session.Ticket(alreadyRunning: false);
        }
    }

    /// <summary>Inserts an already-terminal session a restart recovered from its ledger, so an
    /// operation a crash interrupted still lists and attaches, replaying one final snapshot before
    /// ending. A snapshot for an id already hosted is ignored — a live submit always wins.</summary>
    public void Seed(OperationSessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
            _sessions.TryAdd(
                snapshot.OperationId,
                OperationSession.Seeded(snapshot, _historyLimit, Observer));
    }

    /// <summary>Snapshots every operation the host has hosted since it started, running or ended.</summary>
    public IReadOnlyList<OperationSessionSnapshot> List()
    {
        lock (_gate)
            return _sessions.Values.Select(session => session.Snapshot()).ToArray();
    }

    /// <summary>Waits until no live operation remains, without cancelling any work. True when the
    /// host is idle; false when <paramref name="timeout"/> expires with work still running. A
    /// reloading daemon uses this before unloading the module generation whose handlers that work
    /// may still hold.</summary>
    public async Task<bool> WaitForIdleAsync(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            lock (_gate)
                if (!_sessions.Values.Any(session => !session.IsFinished))
                    return true;
            if (DateTimeOffset.UtcNow >= deadline)
                return false;
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    private Action<OperationProgress>? Observer =>
        _events is null ? null : _events.PublishKernel;

    /// <summary>Whether one operation id is hosted, running or finished.</summary>
    public bool Contains(string operationId)
    {
        lock (_gate)
            return _sessions.ContainsKey(operationId);
    }

    /// <summary>Requests cancellation of one operation; false when no such operation is known.</summary>
    public bool Cancel(string operationId)
    {
        OperationSession? session;
        lock (_gate)
            _sessions.TryGetValue(operationId, out session);
        return session?.Cancel() ?? false;
    }

    /// <summary>Replays one operation's retained history and then tails its live snapshots until it
    /// ends. An unknown id yields nothing; an already-ended operation yields its full history.</summary>
    public IAsyncEnumerable<OperationProgress> Attach(string operationId, CancellationToken ct)
    {
        OperationSession? session;
        lock (_gate)
            _sessions.TryGetValue(operationId, out session);
        return session is null ? EmptyAsync() : session.Attach(ct);
    }

    private static async IAsyncEnumerable<OperationProgress> EmptyAsync()
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}
