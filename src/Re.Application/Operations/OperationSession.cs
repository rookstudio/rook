using System.Threading.Channels;

namespace Re.Application.Operations;

/// <summary>One hosted operation: the work runs once, every reported snapshot is retained in a
/// bounded history and fanned out to live subscribers, and both the history and the live channels
/// close on the first terminal snapshot. All shared state is guarded by one lock, so a snapshot can
/// never slip between an attacher capturing history and subscribing to the live tail.
///
/// Each live subscriber has a bounded queue, exactly like the event hub's fan-out. A reader that
/// falls behind loses its oldest queued snapshots, but every reported snapshot still consumes a
/// sequence number: <see cref="AttachSequenced"/> exposes it so a dropped snapshot leaves a gap the
/// reader can detect, while the snapshot-only <see cref="Attach"/> contract stays unchanged. The
/// newest snapshots — including the terminal one — survive the drop.</summary>
internal sealed class OperationSession
{
    private readonly string _id;
    private readonly string _title;
    private readonly int _historyLimit;
    private readonly int _subscriberLimit;
    private readonly IOperationLedger? _ledger;
    private readonly Action<OperationProgress>? _observer;
    private readonly object _gate = new();
    private readonly List<SequencedProgress> _history = [];
    private readonly List<Channel<SequencedProgress>> _subscribers = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<OperationTerminal> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private OperationStatus _status = OperationStatus.Pending;
    private double _fraction;
    private string? _stage;
    private bool _finalized;
    private bool _terminalPending;
    private long _sequence;
    private readonly DateTimeOffset _startedAt;
    private DateTimeOffset? _completedAt;

    public OperationSession(
        string id,
        string title,
        int historyLimit,
        IOperationLedger? ledger = null,
        DateTimeOffset? startedAt = null,
        Action<OperationProgress>? observer = null,
        int subscriberLimit = OperationEventHub.DefaultSubscriberLimit)
    {
        _id = id;
        _title = title;
        _historyLimit = historyLimit;
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriberLimit, 1);
        _subscriberLimit = subscriberLimit;
        _ledger = ledger;
        _observer = observer;
        _startedAt = startedAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Builds a session that is already terminal — the shape a restarted daemon seeds from
    /// its ledger so an operation a crash interrupted still lists and attaches, replaying one final
    /// snapshot before ending. No work runs and cancellation is a no-op.</summary>
    public static OperationSession Seeded(
        OperationSessionSnapshot snapshot,
        int historyLimit,
        Action<OperationProgress>? observer = null)
    {
        var session = new OperationSession(
            snapshot.OperationId,
            snapshot.Title,
            historyLimit,
            startedAt: snapshot.StartedAt,
            observer: observer);
        session._status = snapshot.Status;
        session._fraction = snapshot.Fraction;
        session._stage = snapshot.Stage;
        session._completedAt = snapshot.CompletedAt ?? DateTimeOffset.UtcNow;
        session._finalized = true;
        var seeded = new OperationProgress(
            snapshot.OperationId, snapshot.Status, snapshot.Stage, snapshot.Stage,
            snapshot.Fraction, 0, 0, 0, 0);
        session._sequence = 1;
        session._history.Add(new SequencedProgress(1, seeded));
        observer?.Invoke(seeded);
        session._completion.TrySetResult(new OperationTerminal(snapshot.Status, snapshot.Stage));
        return session;
    }

    public void Start(
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationTerminal>> run) =>
        _ = Task.Run(async () =>
        {
            // Record the operation in flight before its work touches the world, so a crash between
            // here and the terminal leaves a ledger row the next daemon recovers.
            if (_ledger is not null)
                try
                {
                    await _ledger.RecordStartedAsync(_id, _title, _startedAt, _cts.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A ledger that cannot record must not sink the operation; it only weakens crash
                    // recovery, which is a strict improvement over not running the work at all.
                }

            OperationTerminal terminal;
            try
            {
                terminal = await run(new Sink(this), _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                terminal = new OperationTerminal(OperationStatus.Canceled);
            }
            catch (Exception exception)
            {
                terminal = new OperationTerminal(OperationStatus.Failed, exception.Message);
            }

            Finalize(terminal);

            // A reached terminal — success, failure or cancellation alike — is a clean end, so drop
            // the in-flight row; only a crash now leaves it behind. Cleanup outlives cancellation.
            if (_ledger is not null)
                try
                {
                    await _ledger.RecordEndedAsync(_id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A stale in-flight row costs one redundant recovery pass next start, never
                    // correctness; recovery is idempotent, so a failed delete is survivable.
                }
        });

    public OperationTicket Ticket(bool alreadyRunning) =>
        new(_id, alreadyRunning, _completion.Task);

    /// <summary>Whether the operation has already published its terminal snapshot.</summary>
    public bool IsFinished
    {
        get
        {
            lock (_gate)
                return _finalized;
        }
    }

    public bool Cancel()
    {
        if (!_cts.IsCancellationRequested)
            _cts.Cancel();
        return true;
    }

    public OperationSessionSnapshot Snapshot()
    {
        lock (_gate)
            return new OperationSessionSnapshot(
                _id, _title, _status, _fraction, _stage, _startedAt, _completedAt);
    }

    /// <summary>Snapshots currently queued for live attach readers; never more than the configured
    /// subscriber limit per reader.</summary>
    internal int QueuedCount
    {
        get
        {
            lock (_gate)
                return _subscribers.Sum(subscriber => subscriber.Reader.Count);
        }
    }

    /// <summary>Replays the retained history and then tails the live remainder, mapping the internal
    /// sequence back onto the snapshot-only contract callers already consume. The live tail is
    /// bounded per subscriber and a reader that falls behind sees sequence gaps instead of an
    /// unbounded backlog.</summary>
    public async IAsyncEnumerable<OperationProgress> Attach(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var entry in AttachSequenced(ct).ConfigureAwait(false))
            yield return entry.Progress;
    }

    /// <summary>The same replay-then-tail stream as <see cref="Attach"/>, carrying the session
    /// sequence. A snapshot dropped from a bounded live queue leaves a gap here, which is how the
    /// hub-facing path and tests observe loss without widening the snapshot contract.</summary>
    internal async IAsyncEnumerable<SequencedProgress> AttachSequenced(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        SequencedProgress[] replay;
        Channel<SequencedProgress>? channel = null;
        lock (_gate)
        {
            replay = _history.ToArray();
            if (!_finalized)
            {
                channel = Channel.CreateBounded<SequencedProgress>(
                    new BoundedChannelOptions(_subscriberLimit)
                    {
                        SingleReader = true,
                        SingleWriter = false,
                        FullMode = BoundedChannelFullMode.DropOldest,
                        AllowSynchronousContinuations = false,
                    });
                _subscribers.Add(channel);
            }
        }

        foreach (var entry in replay)
            yield return entry;
        if (channel is null)
            yield break;

        try
        {
            await foreach (var entry in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return entry;
        }
        finally
        {
            lock (_gate)
                _subscribers.Remove(channel);
        }
    }

    private void Report(OperationProgress snapshot)
    {
        bool terminal;
        lock (_gate)
        {
            if (_finalized || _terminalPending)
                return;
            var sequenced = new SequencedProgress(++_sequence, snapshot);
            _history.Add(sequenced);
            if (_history.Count > _historyLimit)
                _history.RemoveAt(0);
            _status = snapshot.Status;
            _fraction = snapshot.Fraction;
            _stage = snapshot.Stage;
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryWrite(sequenced);
            terminal = IsTerminal(snapshot.Status);
            if (terminal)
                _terminalPending = true;
        }
        // The ledger observer runs outside the session lock: it fans out to watchers, never back
        // into this session. The session only reads as finished after the terminal has reached the
        // ledger, so a reused stable id cannot start a new run whose channel then receives the old
        // run's terminal frame.
        _observer?.Invoke(snapshot);
        if (!terminal)
            return;
        lock (_gate)
        {
            _finalized = true;
            _terminalPending = false;
            _completedAt = DateTimeOffset.UtcNow;
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryComplete();
        }
    }

    private void Finalize(OperationTerminal terminal)
    {
        OperationProgress? synthesized = null;
        lock (_gate)
        {
            if (!_finalized)
            {
                var last = _history.Count > 0 ? _history[^1].Progress : null;
                synthesized = new OperationProgress(
                    _id,
                    terminal.Status,
                    last?.StageKey,
                    last?.Stage,
                    terminal.Status == OperationStatus.Succeeded ? 1 : last?.Fraction ?? 0,
                    last?.CompletedFiles ?? 0,
                    last?.TotalFiles ?? 0,
                    last?.CompletedBytes ?? 0,
                    last?.TotalBytes ?? 0,
                    last?.CurrentItem,
                    terminal.Summary);
            }
        }

        if (synthesized is not null)
            Report(synthesized);
        _completion.TrySetResult(terminal);
    }

    private static bool IsTerminal(OperationStatus status) =>
        status is not (OperationStatus.Pending or OperationStatus.Running);

    /// <summary>One reported snapshot with the session sequence that stamped it. The sequence is
    /// monotonic per session; a bounded live queue drops oldest entries, so a reader sees gaps.</summary>
    internal readonly record struct SequencedProgress(long Sequence, OperationProgress Progress);

    private sealed class Sink(OperationSession session) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => session.Report(value);
    }
}
