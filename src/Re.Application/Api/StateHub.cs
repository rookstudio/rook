using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Re.Product.Api;

namespace Re.Application.Api;

/// <summary>The immutable catalog/revision/epoch stamp every snapshot query carries.</summary>
public sealed record StateSnapshot(
    string CatalogGeneration,
    long Revision,
    string DaemonEpoch,
    string CatalogDigest = "");

/// <summary>Tracks the monotonic state revision, catalog generation and daemon boot epoch, retains
/// a bounded state history and fans coalescible state events out to subscribers with explicit
/// resync signals. An optional durable mutation probe detects writes made outside this hub (CLI or
/// module writers sharing the product store) and publishes a typed external-write resync before
/// any snapshot or stream position is trusted.</summary>
public sealed class StateHub
{
    private const int DefaultHistoryLimit = 256;
    private const int DefaultSubscriberLimit = 128;

    private readonly object _gate = new();
    private readonly int _historyLimit;
    private readonly int _subscriberLimit;
    private readonly TimeProvider _time;
    private readonly Func<long>? _externalRevision;
    private readonly TimeSpan _externalProbeInterval;
    private readonly Action<Exception>? _externalProbeError;
    private readonly List<StateEvent> _history = [];
    private readonly List<StateSubscriber> _subscribers = [];
    private long _revision;
    private long _durableRevision;
    private bool _durableObserved;
    private bool _externalProbeFaulted;
    private long _lastExternalWriteRevision;
    private string _catalogGeneration;
    private string _catalogDigest;
    private string _trustMode;
    private string _moduleContractVersion;

    /// <summary>Creates a hub at the supplied initial catalog identity. Every identity field is
    /// required so a composition cannot silently advertise empty or permissive defaults.
    /// <paramref name="daemonEpoch"/> is the process boot epoch carried by snapshots/cursors; when
    /// omitted a fresh epoch is generated so separately created runtimes never alias cursors.</summary>
    public StateHub(
        string catalogGeneration,
        string catalogDigest,
        string trustMode,
        string moduleContractVersion,
        TimeProvider? time = null,
        int historyLimit = DefaultHistoryLimit,
        int subscriberLimit = DefaultSubscriberLimit,
        string? daemonEpoch = null,
        Func<long>? externalRevision = null,
        TimeSpan? externalProbeInterval = null,
        Action<Exception>? externalProbeError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogGeneration);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogDigest);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustMode);
        if (trustMode is not ("permissive" or "pinned"))
        {
            throw new ArgumentException(
                $"The trust mode '{trustMode}' is not a supported closed value.",
                nameof(trustMode));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleContractVersion);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriberLimit, 1);
        _catalogGeneration = catalogGeneration;
        _catalogDigest = catalogDigest;
        _trustMode = trustMode;
        _moduleContractVersion = moduleContractVersion;
        DaemonEpoch = string.IsNullOrWhiteSpace(daemonEpoch)
            ? Guid.NewGuid().ToString("n")
            : daemonEpoch.Trim();
        _externalRevision = externalRevision;
        _externalProbeInterval = externalProbeInterval ?? TimeSpan.FromMilliseconds(500);
        if (_externalProbeInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(externalProbeInterval), "The external probe interval must be positive.");
        }
        _externalProbeError = externalProbeError;
        _time = time ?? TimeProvider.System;
        _historyLimit = historyLimit;
        _subscriberLimit = subscriberLimit;
    }

    /// <summary>The daemon boot epoch carried by every snapshot, cursor and resync event.</summary>
    public string DaemonEpoch { get; }

    /// <summary>The current generation, revision and epoch. A durable external mutation is observed
    /// before the snapshot is returned so cached pages can never outlive an external write.</summary>
    public StateSnapshot Snapshot()
    {
        ObserveExternalMutation();
        lock (_gate)
            return new StateSnapshot(_catalogGeneration, _revision, DaemonEpoch, _catalogDigest);
    }

    /// <summary>Validates a client resume cursor against the live epoch, catalog generation,
    /// revision window and retained history using the same rules as <see cref="WatchAsync"/>.
    /// A durable external mutation is observed first so an acknowledgement can never accept a
    /// cursor that predates an external write.</summary>
    internal bool TryValidateResumeCursor(
        StateCursor cursor,
        out string? resyncReason,
        out StateSnapshot snapshot,
        out string trustMode)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ObserveExternalMutation();
        lock (_gate)
        {
            snapshot = new StateSnapshot(
                _catalogGeneration, _revision, DaemonEpoch, _catalogDigest);
            trustMode = _trustMode;
            resyncReason = ResyncReasonLocked(cursor);
            if (_lastExternalWriteRevision > 0
                && cursor.Revision < _lastExternalWriteRevision
                && (resyncReason is null
                    || resyncReason == StateResyncReasons.HistoryTrimmed))
            {
                resyncReason = StateResyncReasons.ExternalWrite;
            }
            return resyncReason is null;
        }
    }

    /// <summary>Installs the very first generation identity before any watcher or snapshot is served.
    /// Startup recovery needs a core before the generation is loaded; this replaces that provisional
    /// bootstrap identity without emitting a catalog event or bumping the initial revision.</summary>
    internal void InitializeCatalogForStartup(
        string catalogGeneration,
        string catalogDigest,
        string trustMode,
        string moduleContractVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogGeneration);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogDigest);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustMode);
        if (trustMode is not ("permissive" or "pinned"))
            throw new ArgumentException($"Trust mode '{trustMode}' is not supported.", nameof(trustMode));
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleContractVersion);
        lock (_gate)
        {
            _catalogGeneration = catalogGeneration;
            _catalogDigest = catalogDigest;
            _trustMode = trustMode;
            _moduleContractVersion = moduleContractVersion;
            _durableObserved = false;
            _lastExternalWriteRevision = 0;
        }
    }

    /// <summary>Current catalog metadata.</summary>
    internal (string Generation, string Digest, string TrustMode, string ContractVersion) Catalog()
    {
        lock (_gate)
            return (_catalogGeneration, _catalogDigest, _trustMode, _moduleContractVersion);
    }

    /// <summary>Checks the durable external mutation source and, when its revision moved, publishes
    /// one <c>state.external-write</c> resync at a new revision and wakes subscribers. A probe
    /// failure fails closed by publishing one resync (without killing watchers) and is reported to
    /// the optional error seam. Returns whether a resync event was published.</summary>
    public bool ObserveExternalMutation()
    {
        if (_externalRevision is null)
            return false;
        long current;
        try
        {
            current = _externalRevision();
        }
        catch (Exception exception)
        {
            var publishFault = false;
            lock (_gate)
            {
                if (!_externalProbeFaulted)
                {
                    _externalProbeFaulted = true;
                    publishFault = true;
                    PublishExternalWriteResyncLocked();
                }
            }
            if (publishFault)
                ReportProbeError(exception);
            return publishFault;
        }
        lock (_gate)
        {
            _externalProbeFaulted = false;
            if (!_durableObserved)
            {
                _durableObserved = true;
                _durableRevision = current;
                return false;
            }
            if (current == _durableRevision)
                return false;
            _durableRevision = current;
            PublishExternalWriteResyncLocked();
            return true;
        }
    }

    private void PublishExternalWriteResyncLocked()
    {
        var revision = ++_revision;
        _lastExternalWriteRevision = revision;
        var evt = new ResyncRequiredEvent(
            revision,
            _time.GetUtcNow(),
            StateResyncReasons.ExternalWrite)
        {
            CatalogGeneration = _catalogGeneration,
            DaemonEpoch = DaemonEpoch,
        };
        AppendLocked(evt);
    }

    private void ReportProbeError(Exception exception)
    {
        if (_externalProbeError is null)
            return;
        try
        {
            _externalProbeError(exception);
        }
        catch
        {
            // Logging seams must never terminate watchers or mask state events.
        }
    }

    /// <summary>Publishes a domain invalidation and increments the revision.</summary>
    public DomainChangedEvent PublishDomain(
        string domain,
        string? gameId = null,
        string? instanceId = null,
        string? targetId = null,
        string? operationId = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ObserveExternalMutation();
        lock (_gate)
        {
            var revision = ++_revision;
            var evt = new DomainChangedEvent(
                revision,
                _time.GetUtcNow(),
                domain,
                gameId,
                instanceId,
                targetId,
                operationId,
                diagnostics?.Select(ApiRedaction.Redact).ToArray())
            {
                DaemonEpoch = DaemonEpoch,
            };
            AppendLocked(evt);
            return evt;
        }
    }

    /// <summary>Publishes a catalog generation change and increments the revision.</summary>
    public CatalogChangedEvent PublishCatalog(
        string catalogGeneration,
        string catalogDigest,
        string trustMode,
        string moduleContractVersion,
        IReadOnlyList<string>? changedModules = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogGeneration);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogDigest);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustMode);
        if (trustMode is not ("permissive" or "pinned"))
        {
            throw new ArgumentException(
                $"The trust mode '{trustMode}' is not a supported closed value.",
                nameof(trustMode));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleContractVersion);
        ObserveExternalMutation();
        lock (_gate)
        {
            _catalogGeneration = catalogGeneration;
            _catalogDigest = catalogDigest;
            _trustMode = trustMode;
            _moduleContractVersion = moduleContractVersion;
            var revision = ++_revision;
            var evt = new CatalogChangedEvent(
                revision,
                _time.GetUtcNow(),
                _catalogGeneration,
                _catalogDigest,
                _trustMode,
                _moduleContractVersion,
                changedModules ?? [])
            {
                DaemonEpoch = DaemonEpoch,
            };
            AppendLocked(evt);
            return evt;
        }
    }

    /// <summary>Replays state changes after the cursor and tails live changes. An epoch mismatch,
    /// stale history, catalog generation change or out-of-range revision yields one typed resync
    /// event before the live tail.</summary>
    public async IAsyncEnumerable<StateEvent> WatchAsync(
        StateCursor cursor,
        StateQuery? filter,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentException.ThrowIfNullOrWhiteSpace(cursor.CatalogGeneration);
        ObserveExternalMutation();
        var replay = new List<StateEvent>();
        StateSubscriber? subscriber = null;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            var resync = ResyncReasonLocked(cursor);
            if (resync is not null)
            {
                replay.Add(new ResyncRequiredEvent(_revision, now, resync)
                {
                    CatalogGeneration = _catalogGeneration,
                    DaemonEpoch = DaemonEpoch,
                });
            }
            else
            {
                foreach (var item in _history)
                {
                    if (item.Revision > cursor.Revision && Matches(item, filter))
                        replay.Add(item);
                }
            }

            subscriber = new StateSubscriber(filter, _subscriberLimit);
            _subscribers.Add(subscriber);
        }

        using var probeTimer = _externalRevision is null
            ? null
            : new PeriodicTimer(_externalProbeInterval);
        try
        {
            foreach (var item in replay)
                yield return item;
            while (true)
            {
                // Observe external durable writers before trusting the next stream position.
                ObserveExternalMutation();
                ResyncRequiredEvent? resync = null;
                StateEvent[] batch;
                lock (_gate)
                {
                    if (subscriber.Overflowed)
                    {
                        resync = subscriber.Resync ?? new ResyncRequiredEvent(
                            _revision,
                            _time.GetUtcNow(),
                            StateResyncReasons.StreamOverflow)
                        {
                            CatalogGeneration = _catalogGeneration,
                            DaemonEpoch = DaemonEpoch,
                        };
                        subscriber.Overflowed = false;
                        subscriber.Resync = null;
                        subscriber.Pending.Clear();
                        batch = [];
                    }
                    else if (subscriber.Pending.Count > 0)
                    {
                        batch = subscriber.Pending.ToArray();
                        subscriber.Pending.Clear();
                    }
                    else
                    {
                        batch = [];
                    }
                }

                if (resync is not null)
                {
                    yield return resync;
                    continue;
                }
                foreach (var item in batch)
                    yield return item;
                if (batch.Length > 0)
                    continue;
                await WaitForWakeOrProbeAsync(subscriber, probeTimer, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate)
                _subscribers.Remove(subscriber);
        }
    }

    private static async Task WaitForWakeOrProbeAsync(
        StateSubscriber subscriber,
        PeriodicTimer? probeTimer,
        CancellationToken ct)
    {
        if (probeTimer is null)
        {
            await subscriber.Wake.Reader.ReadAsync(ct).ConfigureAwait(false);
            return;
        }
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var wake = subscriber.Wake.Reader.ReadAsync(wait.Token).AsTask();
        var tick = probeTimer.WaitForNextTickAsync(wait.Token).AsTask();
        var completed = await Task.WhenAny(wake, tick).ConfigureAwait(false);
        await wait.CancelAsync().ConfigureAwait(false);
        try
        {
            await completed.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        var other = ReferenceEquals(completed, wake) ? tick : wake;
        try
        {
            await other.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);
    }

    private string? ResyncReasonLocked(StateCursor cursor)
    {
        if (!string.Equals(cursor.DaemonEpoch, DaemonEpoch, StringComparison.Ordinal))
            return StateResyncReasons.EpochChanged;
        if (cursor.Revision < 0 || cursor.Revision > _revision)
            return StateResyncReasons.CursorOutOfRange;
        if (!string.Equals(cursor.CatalogGeneration, _catalogGeneration, StringComparison.Ordinal))
            return StateResyncReasons.CatalogChanged;
        if (_history.Count > 0 && cursor.Revision < _history[0].Revision - 1)
            return StateResyncReasons.HistoryTrimmed;
        return null;
    }

    private void AppendLocked(StateEvent evt)
    {
        _history.Add(evt);
        if (_history.Count > _historyLimit)
            _history.RemoveAt(0);
        foreach (var subscriber in _subscribers)
        {
            if (!Matches(evt, subscriber.Filter))
                continue;
            if (evt is ResyncRequiredEvent explicitResync)
            {
                subscriber.Pending.Clear();
                subscriber.Overflowed = true;
                subscriber.Resync = explicitResync;
                subscriber.Wake.Writer.TryWrite(true);
                continue;
            }
            if (subscriber.Overflowed)
            {
                // Fold every event while overflowed into the resync revision so the client
                // re-queries snapshots at the newest revision before resuming the live tail.
                if (subscriber.Resync is null || !IsExplicitResync(subscriber.Resync))
                    subscriber.Resync = OverflowResync(evt);
                continue;
            }
            if (subscriber.Pending.Count >= subscriber.Limit)
            {
                subscriber.Pending.Clear();
                subscriber.Overflowed = true;
                subscriber.Resync = OverflowResync(evt);
                subscriber.Wake.Writer.TryWrite(true);
                continue;
            }
            subscriber.Pending.Enqueue(evt);
            subscriber.Wake.Writer.TryWrite(true);
        }
    }

    private static bool IsExplicitResync(ResyncRequiredEvent evt) =>
        evt.Reason is StateResyncReasons.EpochChanged
            or StateResyncReasons.CatalogChanged
            or StateResyncReasons.ExternalWrite;

    private ResyncRequiredEvent OverflowResync(StateEvent evt) =>
        new(evt.Revision, evt.At, StateResyncReasons.StreamOverflow)
        {
            CatalogGeneration = _catalogGeneration,
            DaemonEpoch = DaemonEpoch,
        };

    private sealed class StateSubscriber
    {
        public StateSubscriber(StateQuery? filter, int limit)
        {
            Filter = filter;
            Limit = limit;
        }

        public StateQuery? Filter { get; }
        public int Limit { get; }
        public Queue<StateEvent> Pending { get; } = new();
        public bool Overflowed { get; set; }
        public ResyncRequiredEvent? Resync { get; set; }
        public Channel<bool> Wake { get; } = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite,
                AllowSynchronousContinuations = false,
            });
    }

    private static bool Matches(StateEvent evt, StateQuery? filter)
    {
        if (filter is null || evt is not DomainChangedEvent domain)
            return true;
        if (filter.Domains is { Count: > 0 } domains
            && !domains.Contains(domain.Domain, StringComparer.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(filter.GameId)
            && !string.Equals(domain.GameId, filter.GameId, StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(filter.InstanceId)
            && !string.Equals(domain.InstanceId, filter.InstanceId, StringComparison.Ordinal))
        {
            return false;
        }
        return true;
    }
}
