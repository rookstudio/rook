using System.Runtime.CompilerServices;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Bounded, lock-protected async queue used by one stream slot. Enqueue never blocks the
/// connection reader; a full queue refuses the item so the slot can apply its overflow policy.
/// The single consumer observes buffered items in order before a terminal error or completion.</summary>
internal sealed class BoundedAsyncQueue<T>
{
    private readonly object _gate = new();
    private readonly Queue<(T Value, int Bytes)> _items = new();
    private readonly int _maxItems;
    private readonly int _maxBytes;
    private int _bytes;
    private bool _completed;
    private ApiException? _error;
    private TaskCompletionSource<bool>? _waiter;

    internal BoundedAsyncQueue(int maxItems, int maxBytes)
    {
        if (maxItems <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxItems));
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxItems = maxItems;
        _maxBytes = maxBytes;
    }

    internal bool TryEnqueue(T value, int bytes)
    {
        var size = Math.Max(0, bytes);
        lock (_gate)
        {
            if (_completed || _error is not null)
                return false;
            if (_items.Count >= _maxItems)
                return false;
            if (size > _maxBytes || _bytes + size > _maxBytes)
                return false;
            _items.Enqueue((value, size));
            _bytes += size;
            SignalLocked();
            return true;
        }
    }

    /// <summary>Drops every pending item and enqueues one replacement without refusing it.</summary>
    internal void ClearAndEnqueue(T value, int bytes)
    {
        var size = Math.Max(0, bytes);
        lock (_gate)
        {
            if (_completed || _error is not null)
                return;
            _items.Clear();
            _bytes = 0;
            _items.Enqueue((value, size));
            _bytes = size;
            SignalLocked();
        }
    }

    internal void Complete()
    {
        lock (_gate)
        {
            if (_completed)
                return;
            _completed = true;
            SignalLocked();
        }
    }

    internal void Fail(ApiException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
        {
            if (_completed)
                return;
            _error = error;
            _completed = true;
            SignalLocked();
        }
    }

    /// <summary>Drops buffered items and fails the queue immediately.</summary>
    internal void ClearAndFail(ApiException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
        {
            if (_completed)
                return;
            _items.Clear();
            _bytes = 0;
            _error = error;
            _completed = true;
            SignalLocked();
        }
    }

    internal async IAsyncEnumerable<T> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        while (true)
        {
            var hasItem = false;
            T item = default!;
            ApiException? error = null;
            var done = false;
            Task? waitTask = null;
            lock (_gate)
            {
                if (_items.Count > 0)
                {
                    var entry = _items.Dequeue();
                    _bytes -= entry.Bytes;
                    item = entry.Value;
                    hasItem = true;
                }
                else if (_error is not null)
                {
                    error = _error;
                }
                else if (_completed)
                {
                    done = true;
                }
                else
                {
                    _waiter ??= new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    waitTask = _waiter.Task;
                }
            }
            if (error is not null)
                throw error;
            if (done)
                yield break;
            if (hasItem)
            {
                yield return item;
                continue;
            }
            await waitTask!.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void SignalLocked()
    {
        var waiter = _waiter;
        _waiter = null;
        waiter?.TrySetResult(true);
    }
}

/// <summary>Server-assigned stream slot owned by one connection. A slot receives decoded events
/// from the reader loop without blocking it and feeds the consumer enumerator.</summary>
internal abstract class DaemonStreamSlot
{
    internal DaemonConnection? Connection { get; private set; }

    internal uint StreamId { get; private set; }

    internal virtual void Attach(DaemonConnection connection, uint streamId)
    {
        Connection = connection;
        StreamId = streamId;
    }

    internal abstract void Enqueue(DaemonStreamEvent evt, int payloadBytes);

    internal abstract void Complete();

    internal abstract void Fail(ApiException error);
}

/// <summary>Operation stream slot. A consumer that falls behind its bounded queue ends the stream
/// with <c>operation.resync-required</c> and sends <c>StreamCancel</c>; the operation itself keeps
/// running because disconnect/stream cancel is only a detach.</summary>
internal sealed class OperationStreamSlot : DaemonStreamSlot
{
    private readonly BoundedAsyncQueue<OperationEvent> _queue = new(
        DaemonLimits.MaxStreamQueueFrames, DaemonLimits.MaxStreamQueueBytes);

    internal IAsyncEnumerable<OperationEvent> ReadAllAsync(CancellationToken ct) =>
        _queue.ReadAllAsync(ct);

    internal override void Enqueue(DaemonStreamEvent evt, int payloadBytes)
    {
        if (evt is not OperationStreamEvent operation)
        {
            Fail(DaemonErrors.From(new ApiError(
                DaemonErrorCodes.FrameMalformed,
                "An operation stream received a non-operation event.")));
            return;
        }
        if (_queue.TryEnqueue(operation.Event, payloadBytes))
            return;
        Connection?.CancelStreamAfterOverflow(StreamId);
        _queue.ClearAndFail(DaemonErrors.From(new ApiError(
            ApiErrorCodes.OperationResyncRequired,
            "The operation stream consumer fell behind and its bounded queue overflowed.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["streamId"] = StreamId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })));
    }

    internal override void Complete() => _queue.Complete();

    internal override void Fail(ApiException error) => _queue.Fail(error);
}

/// <summary>State stream slot. When its bounded queue overflows, pending events are dropped and a
/// synthetic <see cref="ResyncRequiredEvent"/> with reason <c>stream.overflow</c> carrying the last
/// dropped revision/catalog/epoch is enqueued so the consumer resynchronizes without the reader
/// ever blocking.</summary>
internal sealed class StateStreamSlot : DaemonStreamSlot
{
    private readonly BoundedAsyncQueue<StateEvent> _queue = new(
        DaemonLimits.MaxStreamQueueFrames, DaemonLimits.MaxStreamQueueBytes);
    private long _lastRevision;
    private string? _catalogGeneration;
    private string? _daemonEpoch;

    internal IAsyncEnumerable<StateEvent> ReadAllAsync(CancellationToken ct) =>
        _queue.ReadAllAsync(ct);

    internal override void Enqueue(DaemonStreamEvent evt, int payloadBytes)
    {
        if (evt is not StateStreamEvent state)
        {
            Fail(DaemonErrors.From(new ApiError(
                DaemonErrorCodes.FrameMalformed,
                "A state stream received a non-state event.")));
            return;
        }
        var item = state.Event;
        Track(item);
        if (_queue.TryEnqueue(item, payloadBytes))
            return;
        var synthetic = new ResyncRequiredEvent(
            _lastRevision,
            DateTimeOffset.UtcNow,
            StateResyncReasons.StreamOverflow)
        {
            CatalogGeneration = _catalogGeneration,
            DaemonEpoch = _daemonEpoch,
        };
        _queue.ClearAndEnqueue(synthetic, 0);
    }

    internal override void Complete() => _queue.Complete();

    internal override void Fail(ApiException error) => _queue.Fail(error);

    private void Track(StateEvent evt)
    {
        if (evt.DaemonEpoch is { } epoch)
        {
            if (_daemonEpoch is not null
                && !string.Equals(_daemonEpoch, epoch, StringComparison.Ordinal))
            {
                _lastRevision = evt.Revision;
            }
            _daemonEpoch = epoch;
        }
        if (evt.Revision > _lastRevision)
            _lastRevision = evt.Revision;
        if (evt is CatalogChangedEvent catalog)
            _catalogGeneration = catalog.CatalogGeneration;
        else if (evt is ResyncRequiredEvent { CatalogGeneration: { } generation })
            _catalogGeneration = generation;
    }
}

/// <summary>Owned handle to one registered server stream. Disposing cancels the tail with
/// <c>StreamCancel</c> when the stream is still registered; it never cancels the operation.</summary>
internal sealed class DaemonStreamHandle : IAsyncDisposable
{
    private readonly DaemonConnection _connection;
    private readonly uint _streamId;
    private int _disposed;

    internal DaemonStreamHandle(DaemonConnection connection, uint streamId)
    {
        _connection = connection;
        _streamId = streamId;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;
        return _connection.CancelStreamAsync(_streamId);
    }
}
