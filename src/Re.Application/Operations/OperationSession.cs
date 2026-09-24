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
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset? _completedAt;

    public OperationSession(string id, string title, int historyLimit)
    {
        _id = id;
        _title = title;
        _historyLimit = historyLimit;
    }

    public void Start(
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationTerminal>> run) =>
        _ = Task.Run(async () =>
        {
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
        });

    public OperationTicket Ticket(bool alreadyRunning) =>
        new(_id, alreadyRunning, _completion.Task);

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
                    last?.CurrentItem));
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
