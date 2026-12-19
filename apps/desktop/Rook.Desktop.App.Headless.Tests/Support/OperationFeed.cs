using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Re.Product.Api;

namespace Rook.Desktop.App.Headless.Tests.Support;

/// <summary>In-memory operation event source with retained history for replay after a sequence and
/// a live tail for watchers that opened before terminal completion.</summary>
internal sealed class OperationFeed
{
    private readonly object _gate = new();
    private readonly List<OperationEvent> _history = [];
    private readonly Channel<OperationEvent> _channel = Channel.CreateUnbounded<OperationEvent>();
    private readonly List<long> _watchStarts = [];
    private bool _completed;

    public IReadOnlyList<long> WatchStarts
    {
        get { lock (_gate) return _watchStarts.ToArray(); }
    }

    public IReadOnlyList<OperationEvent> History
    {
        get { lock (_gate) return _history.ToArray(); }
    }

    public void Emit(OperationEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        lock (_gate)
        {
            _history.Add(evt);
            if (evt is OperationFinishedEvent)
                _completed = true;
        }
        _channel.Writer.TryWrite(evt);
    }

    public IAsyncEnumerable<OperationEvent> Watch(
        string operationId,
        long afterSequence,
        CancellationToken ct)
    {
        OperationEvent[] replay;
        bool live;
        lock (_gate)
        {
            _watchStarts.Add(afterSequence);
            replay = _history.Where(evt => evt.Sequence > afterSequence).ToArray();
            live = !_completed;
        }
        return ReadAsync(replay, live, ct);
    }

    public static async IAsyncEnumerable<OperationEvent> Failing(
        ApiError error,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        if (!ct.IsCancellationRequested)
            throw new ApiException(error);
        yield break;
    }

    private async IAsyncEnumerable<OperationEvent> ReadAsync(
        OperationEvent[] replay,
        bool live,
        [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var evt in replay)
            yield return evt;
        if (!live)
            yield break;
        await foreach (var evt in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            yield return evt;
    }
}
