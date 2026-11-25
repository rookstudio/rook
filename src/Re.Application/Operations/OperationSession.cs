using System.Threading.Channels;

namespace Re.Application.Operations;

/// <summary>One hosted operation: the work runs once, every reported snapshot is retained in a
/// bounded history and fanned out to live subscribers, and both the history and the live channels
/// close on the first terminal snapshot. All shared state is guarded by one lock, so a snapshot can
/// never slip between an attacher capturing history and subscribing to the live tail.</summary>
internal sealed class OperationSession
{
    private readonly string _id;
    private readonly string _title;
    private readonly int _historyLimit;
    private readonly IOperationLedger? _ledger;
    private readonly object _gate = new();
    private readonly List<OperationProgress> _history = [];
    private readonly List<Channel<OperationProgress>> _subscribers = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<OperationTerminal> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private OperationStatus _status = OperationStatus.Pending;
    private double _fraction;
    private string? _stage;
    private bool _finalized;
    private readonly DateTimeOffset _startedAt;
    private DateTimeOffset? _completedAt;

    public OperationSession(
        string id,
        string title,
        int historyLimit,
        IOperationLedger? ledger = null,
        DateTimeOffset? startedAt = null)
    {
        _id = id;
        _title = title;
        _historyLimit = historyLimit;
        _ledger = ledger;
        _startedAt = startedAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Builds a session that is already terminal — the shape a restarted daemon seeds from
    /// its ledger so an operation a crash interrupted still lists and attaches, replaying one final
    /// snapshot before ending. No work runs and cancellation is a no-op.</summary>
    public static OperationSession Seeded(OperationSessionSnapshot snapshot, int historyLimit)
    {
        var session = new OperationSession(
            snapshot.OperationId, snapshot.Title, historyLimit, startedAt: snapshot.StartedAt);
        session._status = snapshot.Status;
        session._fraction = snapshot.Fraction;
        session._stage = snapshot.Stage;
        session._completedAt = snapshot.CompletedAt ?? DateTimeOffset.UtcNow;
        session._finalized = true;
        session._history.Add(new OperationProgress(
            snapshot.OperationId, snapshot.Status, snapshot.Stage, snapshot.Stage,
            snapshot.Fraction, 0, 0, 0, 0));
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

    public async IAsyncEnumerable<OperationProgress> Attach(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        OperationProgress[] replay;
        Channel<OperationProgress>? channel = null;
        lock (_gate)
        {
            replay = _history.ToArray();
            if (!_finalized)
            {
                channel = Channel.CreateUnbounded<OperationProgress>(
                    new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
                _subscribers.Add(channel);
            }
        }

        foreach (var snapshot in replay)
            yield return snapshot;
        if (channel is null)
            yield break;

        try
        {
            await foreach (var snapshot in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return snapshot;
        }
        finally
        {
            lock (_gate)
                _subscribers.Remove(channel);
        }
    }

    private void Report(OperationProgress snapshot)
    {
        lock (_gate)
        {
            if (_finalized)
                return;
            _history.Add(snapshot);
            if (_history.Count > _historyLimit)
                _history.RemoveAt(0);
            _status = snapshot.Status;
            _fraction = snapshot.Fraction;
            _stage = snapshot.Stage;
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryWrite(snapshot);
            if (!IsTerminal(snapshot.Status))
                return;
            _finalized = true;
            _completedAt = DateTimeOffset.UtcNow;
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryComplete();
        }
    }

    private void Finalize(OperationTerminal terminal)
    {
        lock (_gate)
        {
            if (!_finalized)
            {
                var last = _history.Count > 0 ? _history[^1] : null;
                Report(new OperationProgress(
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
                    terminal.Summary));
            }

            _completion.TrySetResult(terminal);
        }
    }

    private static bool IsTerminal(OperationStatus status) =>
        status is not (OperationStatus.Pending or OperationStatus.Running);

    private sealed class Sink(OperationSession session) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => session.Report(value);
    }
}
