using System.Threading.Channels;

namespace Re.Application.Operations;

/// <summary>The one ledger of operation events. Every hosted operation — a kernel operation's
/// progress snapshots and a command session's log, progress, prompt, result and finished frames —
/// publishes here. Each operation keeps a bounded, strictly sequence-numbered history and fans new
/// frames out to live subscribers, so a watcher that resumes from <c>afterSequence</c> sees every
/// event exactly once: the history replay and the live subscription are captured under one lock.
///
/// Each live subscriber also has a bounded queue. When one falls behind, the hub drops its oldest
/// queued frames and keeps the newest frames up to the subscriber limit (256 by default), so a
/// watcher that stops reading can never retain an unbounded backlog. The drop is
/// observable through the per-operation sequence numbers: every published frame still consumes a
/// sequence, so a late reader sees gaps where frames were discarded. The newest frames — including
/// the terminal <c>finished</c> frame — survive, which lets a stalled reader resume at the current
/// state and end cleanly instead of replaying stale output.
///
/// An unfiltered subscription is live-only, matching the desktop contract that only a named
/// operation has a replayable past.</summary>
public sealed class OperationEventHub
{
    private const int DefaultHistoryLimit = 2048;
    /// <summary>Frames one live subscriber — filtered or unfiltered — may fall behind before the
    /// hub starts dropping its oldest queued frames; 256 by default. A watcher that stops reading
    /// therefore holds a bounded reference set no matter how much, or how large, the event stream
    /// becomes. The session fan-out uses the same bound.</summary>
    internal const int DefaultSubscriberLimit = 256;
    /// <summary>Finished command channels kept replayable, mirroring the desktop's operation
    /// retention. Kernel channels are retained like their host, which never forgets an id.</summary>
    private const int CompletedRetention = 32;

    private readonly int _historyLimit;
    private readonly int _subscriberLimit;
    private readonly object _gate = new();
    private readonly Dictionary<string, OperationChannel> _operations = new(StringComparer.Ordinal);
    private readonly List<Channel<DaemonFrame>> _live = [];
    private long _completedOrder;

    /// <summary>Creates a ledger retaining at most <paramref name="historyLimit"/> frames per
    /// operation and at most 256 pending frames per live subscriber, so neither a long run nor a
    /// stalled watcher can grow memory without bound. The newest frames are kept in both cases.</summary>
    public OperationEventHub(int historyLimit = DefaultHistoryLimit)
        : this(historyLimit, DefaultSubscriberLimit)
    {
    }

    /// <summary>Creates a ledger with an explicit live-subscriber limit, letting a host or test
    /// tighten the fan-out bound without changing the public constructor.</summary>
    internal OperationEventHub(int historyLimit, int subscriberLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriberLimit, 1);
        _historyLimit = historyLimit;
        _subscriberLimit = subscriberLimit;
    }

    /// <summary>Declares an operation before its first event, so a watcher that subscribes between
    /// the start acknowledgement and the first frame still receives everything.</summary>
    public void Open(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
            GetOrCreate(operationId);
    }

    /// <summary>Reopens an operation id that already reached its terminal so a new run under the
    /// same id publishes instead of being dropped. The sequence stays monotonic: a watcher that
    /// resumes from its old checkpoint still receives the new run's events, and one that replays
    /// from zero sees the new history. A live operation is left untouched.</summary>
    public void Reopen(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
        {
            var channel = GetOrCreate(operationId);
            if (!channel.Completed)
                return;
            channel.Completed = false;
            channel.CompletedOrder = 0;
            channel.History.Clear();
        }
    }

    /// <summary>The newest sequence published for an operation; zero when it has none.</summary>
    public long LastSequence(string operationId)
    {
        lock (_gate)
            return _operations.TryGetValue(operationId, out var channel) ? channel.Sequence : 0;
    }

    /// <summary>Frames currently queued for one operation's live subscribers; never more than the
    /// configured subscriber limit per subscriber.</summary>
    internal int QueuedFrameCount(string operationId)
    {
        lock (_gate)
            return _operations.TryGetValue(operationId, out var channel)
                ? channel.Subscribers.Sum(subscriber => subscriber.Reader.Count)
                : 0;
    }

    /// <summary>Frames currently queued for all unfiltered live subscribers; never more than the
    /// configured subscriber limit per subscriber.</summary>
    internal int LiveQueuedFrameCount
    {
        get
        {
            lock (_gate)
                return _live.Sum(subscriber => subscriber.Reader.Count);
        }
    }

    /// <summary>Publishes one frame under <paramref name="operationId"/>, stamping the next sequence
    /// and delivering it to history, the operation's live subscribers and the unfiltered tail. A
    /// subscriber that is at its queue limit loses its oldest pending frame to make room, leaving a
    /// sequence gap it can detect; the terminal frame is always the newest, so it survives such a
    /// drop. A <c>finished</c> frame closes the operation's subscribers; later frames are ignored.
    /// Kernel channels pass <paramref name="retain"/> so their host's stable ids keep replayable
    /// history for as long as the host lists them.</summary>
    public void Publish(string operationId, DaemonFrame frame, bool retain = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            var channel = GetOrCreate(operationId);
            channel.Retain |= retain;
            if (channel.Completed)
                return;
            var stamped = frame with
            {
                OperationId = operationId,
                Sequence = ++channel.Sequence,
            };
            channel.History.Add(stamped);
            if (channel.History.Count > _historyLimit)
                channel.History.RemoveAt(0);
            foreach (var subscriber in channel.Subscribers)
                subscriber.Writer.TryWrite(stamped);
            foreach (var subscriber in _live)
                subscriber.Writer.TryWrite(stamped);
            if (frame.Type != DaemonFrame.FinishedKind)
                return;
            channel.Completed = true;
            channel.CompletedOrder = ++_completedOrder;
            foreach (var subscriber in channel.Subscribers)
                subscriber.Writer.TryComplete();
            channel.Subscribers.Clear();
            if (channel.Retain)
                return;
            var retired = _operations
                .Where(pair => !pair.Value.Retain && pair.Value.Completed)
                .OrderBy(pair => pair.Value.CompletedOrder)
                .Take(Math.Max(0, _operations.Count(pair => !pair.Value.Retain && pair.Value.Completed)
                    - CompletedRetention))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (var id in retired)
                _operations.Remove(id);
        }
    }

    /// <summary>Publishes one kernel progress snapshot, plus the terminal <c>finished</c> frame the
    /// stream needs to end when the snapshot is terminal.</summary>
    public void PublishKernel(OperationProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        Publish(progress.OperationId, new DaemonFrame(
            DaemonFrame.ProgressKind, Progress: progress), retain: true);
        if (progress.Status is not (OperationStatus.Pending or OperationStatus.Running))
            Publish(progress.OperationId, new DaemonFrame(
                DaemonFrame.FinishedKind,
                Status: StatusText(progress.Status),
                ErrorText: progress.Summary ?? string.Empty,
                ExitCode: progress.Status == OperationStatus.Succeeded ? 0 : 1), retain: true);
    }

    /// <summary>Replays one operation's retained frames after <paramref name="afterSequence"/>, then
    /// tails its live remainder. An operation that already finished completes after its replay; an
    /// operation declared but silent simply waits. Replay comes from the bounded history, so it is
    /// contiguous; the live tail is bounded per subscriber and a reader that falls behind sees
    /// sequence gaps instead of an unbounded backlog.</summary>
    public async IAsyncEnumerable<DaemonFrame> Subscribe(
        string operationId,
        long afterSequence,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        DaemonFrame[] replay;
        Channel<DaemonFrame>? channel = null;
        lock (_gate)
        {
            var operation = GetOrCreate(operationId);
            replay = operation.History.Where(frame => frame.Sequence > afterSequence).ToArray();
            if (!operation.Completed)
            {
                channel = NewSubscriber();
                operation.Subscribers.Add(channel);
            }
        }

        foreach (var frame in replay)
            yield return frame;
        if (channel is null)
            yield break;

        try
        {
            await foreach (var frame in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return frame;
        }
        finally
        {
            lock (_gate)
                if (_operations.TryGetValue(operationId, out var operation))
                    operation.Subscribers.Remove(channel);
        }
    }

    /// <summary>Streams every operation's new frames from now on. No replay: an unfiltered watcher has
    /// no single operation whose history could define a resume point. Its queue is bounded like a
    /// filtered subscriber's, so a stalled watcher sees per-operation sequence gaps rather than an
    /// unbounded backlog.</summary>
    public async IAsyncEnumerable<DaemonFrame> SubscribeAll(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var channel = NewSubscriber();
        lock (_gate)
            _live.Add(channel);
        try
        {
            await foreach (var frame in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return frame;
        }
        finally
        {
            lock (_gate)
                _live.Remove(channel);
        }
    }

    /// <summary>Maps an internal status to the lowercase word the desktop already renders, keeping
    /// command and kernel operations indistinguishable in one list.</summary>
    public static string StatusText(OperationStatus status) => status switch
    {
        OperationStatus.Pending => "pending",
        OperationStatus.Running => "running",
        OperationStatus.Succeeded => "succeeded",
        OperationStatus.Failed => "failed",
        OperationStatus.Canceled => "cancelled",
        OperationStatus.RecoveryRequired => "recovery-required",
        _ => status.ToString().ToLowerInvariant(),
    };

    private OperationChannel GetOrCreate(string operationId)
    {
        // Callers hold _gate.
        if (_operations.TryGetValue(operationId, out var channel))
            return channel;
        channel = new OperationChannel();
        _operations[operationId] = channel;
        return channel;
    }

    /// <summary>Creates the bounded queue behind one live subscription. Drop-oldest is deliberate:
    /// a watcher that stalled past the limit keeps the freshest frames and the terminal frame
    /// instead of replaying a stale prefix, and the discarded sequences remain visible as gaps.</summary>
    private Channel<DaemonFrame> NewSubscriber() =>
        Channel.CreateBounded<DaemonFrame>(new BoundedChannelOptions(_subscriberLimit)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
            // Writes happen under _gate; never run a reader continuation inline from Publish.
            AllowSynchronousContinuations = false,
        });

    private sealed class OperationChannel
    {
        public long Sequence;
        public readonly List<DaemonFrame> History = [];
        public readonly List<Channel<DaemonFrame>> Subscribers = [];
        public bool Completed;
        public bool Retain;
        public long CompletedOrder;
    }
}
