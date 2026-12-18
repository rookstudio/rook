using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Session;

namespace Rook.Desktop.Core.State;

/// <summary>Lifecycle status of the state-watch subscription.</summary>
public enum StateWatchStatus
{
    /// <summary>No watch loop is active.</summary>
    Stopped,

    /// <summary>The initial cursor is being resolved or the stream is starting.</summary>
    Connecting,

    /// <summary>The watch stream is active.</summary>
    Connected,

    /// <summary>The stream dropped and the watch loop is backing off before resubscribing.</summary>
    Reconnecting,

    /// <summary>The watch loop exhausted its bounded reconnect attempts.</summary>
    Faulted,
}

/// <summary>Options for <see cref="ApplicationStateCoordinator"/> reconnect behavior.</summary>
public sealed record ApplicationStateCoordinatorOptions
{
    /// <summary>Initial delay after a dropped watch stream.</summary>
    public TimeSpan ReconnectBaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Upper bound applied to exponential reconnect backoff.</summary>
    public TimeSpan ReconnectMaxDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Number of consecutive stream failures tolerated before the coordinator faults.</summary>
    public int MaxReconnectAttempts { get; init; } = 8;

    /// <summary>Clock used for scheduled delays.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>Owns the state cursor, maps host state events to explicit invalidation callbacks and
/// maintains the watch subscription with bounded reconnect backoff. It never starts or stops the
/// daemon and never hides a failed subscription as connected.</summary>
public sealed class ApplicationStateCoordinator : IAsyncDisposable
{
    private const int MaxRetiredEpochs = 16;
    private readonly IApplicationApi _api;
    private readonly IDaemonControl? _control;
    private readonly ApplicationStateCoordinatorOptions _options;
    private readonly StateQuery? _filter;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly HashSet<string> _retiredEpochs = new(StringComparer.Ordinal);
    private readonly Queue<string> _retiredEpochOrder = new();
    private StateCursor? _cursor;
    private StateStamp? _stamp;
    private StateWatchStatus _status = StateWatchStatus.Stopped;
    private ApiError? _lastFault;
    private long _resetVersion;
    private CancellationTokenSource? _runCts;
    private Task? _loop;
    private bool _resyncAcknowledgmentPending;
    private long _resyncGeneration;
    private long _acknowledgedGeneration;
    private bool _ackInFlight;
    private bool _ackRetryRequested;
    private long _ackAttemptGeneration;
    private CancellationTokenSource? _ackAttemptCts;
    private Task<AcknowledgeResyncReply?> _ackTask = Task.FromResult<AcknowledgeResyncReply?>(null);
    private AcknowledgeResyncReply? _lastAckReply;
    private ApiError? _ackError;
    private bool _disposed;

    /// <summary>Creates a coordinator over a host API and optional daemon control. When
    /// <paramref name="initialCursor"/> is omitted, <see cref="StartAsync"/> resolves the cursor
    /// from a running daemon status snapshot. Resync events are acknowledged through the control
    /// surface with the current cursor and epoch.</summary>
    public ApplicationStateCoordinator(
        IApplicationApi api,
        IDaemonControl? control = null,
        ApplicationStateCoordinatorOptions? options = null,
        StateCursor? initialCursor = null,
        StateQuery? filter = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _control = control;
        _options = options ?? new ApplicationStateCoordinatorOptions();
        _filter = filter;
        if (_options.ReconnectBaseDelay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "ReconnectBaseDelay must be positive.");
        if (_options.ReconnectMaxDelay < _options.ReconnectBaseDelay)
            throw new ArgumentOutOfRangeException(nameof(options), "ReconnectMaxDelay must not be smaller than ReconnectBaseDelay.");
        if (_options.MaxReconnectAttempts < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxReconnectAttempts must not be negative.");
        if (initialCursor is not null)
            InitializeCursor(initialCursor);
    }

    /// <summary>Raised after any state event updates the cursor and stamp.</summary>
    public event Action<StateStamp>? StampChanged;

    /// <summary>Raised for a host domain mutation so scoped caches can invalidate precisely.</summary>
    public event Action<DomainChangedEvent>? DomainInvalidated;

    /// <summary>Raised when the module catalog generation changes.</summary>
    public event Action<CatalogChangedEvent>? CatalogChanged;

    /// <summary>Raised when the host requires a full client resync.</summary>
    public event Action<ResyncRequiredEvent>? ResyncRequired;

    /// <summary>Raised when the watch stream status changes.</summary>
    public event Action<StateWatchStatus>? StatusChanged;

    /// <summary>Raised for each recoverable watch failure.</summary>
    public event Action<ApiError>? WatchError;

    /// <summary>Raised after the watch loop exhausts reconnect attempts.</summary>
    public event Action<ApiError>? Faulted;

    /// <summary>Raised after the daemon accepts a resync acknowledgement with its authoritative
    /// reply.</summary>
    public event Action<AcknowledgeResyncReply>? ResyncAcknowledged;

    /// <summary>Raised when a resync acknowledgement attempt fails; the pending acknowledgement
    /// remains retryable and local resynced state is preserved.</summary>
    public event Action<ApiError>? ResyncAcknowledgementFailed;

    /// <summary>Current state stamp, or null before an initial cursor is resolved.</summary>
    public StateStamp? CurrentStamp
    {
        get { lock (_gate) return _stamp; }
    }

    /// <summary>Current host-issued cursor.</summary>
    public StateCursor? Cursor
    {
        get { lock (_gate) return _cursor; }
    }

    /// <summary>Current watch subscription status.</summary>
    public StateWatchStatus Status
    {
        get { lock (_gate) return _status; }
    }

    /// <summary>Incremented on every catalog change, resync, epoch change or full reset. Cache
    /// entries remember the value they were loaded under and refuse to serve across a reset.</summary>
    public long ResetVersion
    {
        get { lock (_gate) return _resetVersion; }
    }

    /// <summary>The fatal error after the watch loop faults, or null.</summary>
    public ApiError? LastFault
    {
        get { lock (_gate) return _lastFault; }
    }

    /// <summary>Whether a local resync has been applied whose acknowledgement has not yet been
    /// accepted by the daemon. It stays true across failures, cancellation and restarts until the
    /// server accepts a current cursor.</summary>
    public bool ResyncAcknowledgementPending
    {
        get { lock (_gate) return _resyncAcknowledgmentPending; }
    }

    /// <summary>The typed, redacted error of the last failed acknowledgement attempt, or null after
    /// acceptance or before an attempt.</summary>
    public ApiError? ResyncAcknowledgementError
    {
        get { lock (_gate) return _ackError; }
    }

    /// <summary>The last accepted acknowledgement reply, or null before server acceptance.</summary>
    public AcknowledgeResyncReply? LastResyncAcknowledgement
    {
        get { lock (_gate) return _lastAckReply; }
    }

    /// <summary>Starts watching host state. Idempotent while a loop is already active. When no
    /// cursor was supplied at construction, resolves it from the daemon status snapshot and fails
    /// explicitly with the host's incompatible/unavailable code rather than inventing a cursor.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StartCoreAsync(CancellationToken ct)
    {
        StateCursor? existing;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loop is { IsCompleted: false } && _runCts is not null)
                return;
            existing = _cursor;
            if (_runCts is not null)
            {
                _runCts.Cancel();
                _runCts.Dispose();
                _runCts = null;
                _loop = null;
            }
        }

        var cursor = existing ?? await ResolveInitialCursorAsync(ct).ConfigureAwait(false);
        InitializeCursor(cursor);

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _runCts = cts;
            _lastFault = null;
        }
        SetStatus(StateWatchStatus.Connecting);
        var loop = Task.Run(() => WatchLoopAsync(cts.Token), CancellationToken.None);
        lock (_gate)
            _loop = loop;
    }

    /// <summary>Stops the watch loop. Does not stop the daemon and does not cancel hosted
    /// operations.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopCoreAsync(CancellationToken ct)
    {
        CancellationTokenSource? cts;
        CancellationTokenSource? ackCts;
        Task? loop;
        lock (_gate)
        {
            cts = _runCts;
            ackCts = _ackAttemptCts;
            loop = _loop;
            _runCts = null;
            _loop = null;
        }

        if (ackCts is not null)
            TryCancel(ackCts);
        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            if (loop is not null)
            {
                try
                {
                    await loop.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            cts.Dispose();
        }
        SetStatus(StateWatchStatus.Stopped);
    }

    /// <summary>Restarts the subscription from the last observed cursor. After a daemon restart the
    /// old cursor yields an explicit epoch resync event, which resets caches and acknowledges
    /// resync.</summary>
    public async Task RestartAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
            await StartCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>Restarts the subscription from an explicit cursor, used when a caller already
    /// knows the current host stamp (for example an in-process runtime or a fresh status read).
    /// A cursor with a new epoch or catalog generation resets cached/feed state and requests a
    /// resync acknowledgement before the watch reopens; an already retired or stale cursor is
    /// rejected without stopping the live watch. A current or equivalent cursor intentionally
    /// reopens the watch from the current state.</summary>
    public async Task RestartAsync(StateCursor cursor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ValidateCursor(cursor);
        if (IsStaleSnapshot(cursor))
            return;
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
        ObserveSnapshot(cursor);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cursor is null)
                InitializeCursor(cursor);
            await StartCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
        }
        try
        {
            await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        var stop = false;
        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                stop = true;
            }
            if (stop)
                await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
        if (stop)
            _lifecycleGate.Dispose();
    }

    private async Task<StateCursor> ResolveInitialCursorAsync(CancellationToken ct)
    {
        if (_control is null)
        {
            throw new ApiException(new ApiError(
                DesktopErrorCodes.StateUnavailable,
                "No initial state cursor is available; supply one or a daemon control."));
        }
        DaemonClientStatus status;
        try
        {
            status = await _control.GetStatusAsync(ct).ConfigureAwait(false);
        }
        catch (ApiException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ApiException(new ApiError(
                DaemonErrorCodes.Unavailable,
                "The daemon status could not be read.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                }));
        }

        if (status.IncompatibleReason is { } incompatible)
        {
            throw new ApiException(new ApiError(
                incompatible,
                "The daemon endpoint answered with an incompatible protocol; restart the daemon."));
        }
        if (!status.Running || status.Snapshot is not { } snapshot)
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["endpoint"] = status.Endpoint,
                ["listening"] = status.Listening ? "true" : "false",
            };
            throw new ApiException(new ApiError(
                DaemonErrorCodes.Unavailable,
                "The Rook daemon is not running; state cannot be watched.",
                details));
        }
        return new StateCursor(
            snapshot.StateRevision,
            snapshot.CatalogGeneration,
            snapshot.DaemonEpoch);
    }

    private void InitializeCursor(StateCursor cursor)
    {
        ValidateCursor(cursor);
        lock (_gate)
        {
            _cursor = cursor;
            _stamp = new StateStamp(cursor.CatalogGeneration, cursor.Revision, cursor.DaemonEpoch);
        }
    }

    private static void ValidateCursor(StateCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (string.IsNullOrWhiteSpace(cursor.CatalogGeneration))
            throw new ArgumentException("CatalogGeneration is required.", nameof(cursor));
        if (string.IsNullOrWhiteSpace(cursor.DaemonEpoch))
            throw new ArgumentException("DaemonEpoch is required.", nameof(cursor));
        if (cursor.Revision < 0)
            throw new ArgumentOutOfRangeException(nameof(cursor), "Revision must not be negative.");
    }

    private async Task WatchLoopAsync(CancellationToken ct)
    {
        var failures = 0;
        var pendingConnected = true;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                EnsurePendingResyncAcknowledgement();
                StateCursor cursor;
                lock (_gate)
                {
                    if (_cursor is null)
                        return;
                    cursor = _cursor;
                }
                try
                {
                    await foreach (var evt in _api.WatchStateAsync(cursor, _filter, ct).ConfigureAwait(false))
                    {
                        failures = 0;
                        if (pendingConnected)
                        {
                            pendingConnected = false;
                            SetStatus(StateWatchStatus.Connected);
                        }
                        ApplyEvent(evt);
                    }
                    ct.ThrowIfCancellationRequested();
                    throw new ApiException(new ApiError(
                        DaemonErrorCodes.ConnectionClosed,
                        "The host state watch stream ended unexpectedly."));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    var error = exception is ApiException api
                        ? api.Error
                        : new ApiError(
                            DaemonErrorCodes.ConnectionClosed,
                            ApiRedaction.RedactText(exception.Message));
                    failures++;
                    if (failures > _options.MaxReconnectAttempts)
                    {
                        lock (_gate)
                        {
                            _lastFault = error;
                            _status = StateWatchStatus.Faulted;
                        }
                        Faulted?.Invoke(error);
                        StatusChanged?.Invoke(StateWatchStatus.Faulted);
                        return;
                    }
                    pendingConnected = true;
                    SetStatus(StateWatchStatus.Reconnecting);
                    WatchError?.Invoke(error);
                    await DelayAsync(Backoff(failures), ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private void ApplyEvent(StateEvent evt)
    {
        StateStamp stamp;
        bool requiresAck;
        CatalogChangedEvent? catalogChanged = null;
        lock (_gate)
        {
            if (_cursor is null)
                return;
            var previousEpoch = _cursor.DaemonEpoch;
            var epoch = evt.DaemonEpoch ?? previousEpoch;
            var epochChanged = !string.Equals(epoch, previousEpoch, StringComparison.Ordinal);
            if (epochChanged && _retiredEpochs.Contains(epoch))
                return;
            if (epochChanged)
                RetireEpochLocked(previousEpoch);
            var revision = epochChanged ? evt.Revision : Math.Max(_cursor.Revision, evt.Revision);
            var generation = evt switch
            {
                CatalogChangedEvent catalog => catalog.CatalogGeneration,
                ResyncRequiredEvent { CatalogGeneration: { } resyncGeneration } => resyncGeneration,
                _ => _cursor.CatalogGeneration,
            };
            var generationChanged = !string.Equals(
                generation, _cursor.CatalogGeneration, StringComparison.Ordinal);
            _cursor = new StateCursor(revision, generation, epoch);
            _stamp = new StateStamp(generation, revision, epoch);
            var resyncEvent = evt is ResyncRequiredEvent;
            if (resyncEvent && generationChanged)
            {
                catalogChanged = new CatalogChangedEvent(
                    revision,
                    evt.At,
                    generation,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    [])
                {
                    DaemonEpoch = epoch,
                };
            }
            if (resyncEvent || evt is CatalogChangedEvent || epochChanged || generationChanged)
                _resetVersion++;
            requiresAck = resyncEvent || epochChanged;
            if (requiresAck && _control is not null)
                MarkResyncPendingLocked();
            stamp = _stamp.Value;
        }

        switch (evt)
        {
            case DomainChangedEvent domain:
                DomainInvalidated?.Invoke(domain);
                break;
            case CatalogChangedEvent catalog:
                CatalogChanged?.Invoke(catalog);
                break;
            case ResyncRequiredEvent resync:
                ResyncRequired?.Invoke(resync);
                break;
        }
        if (catalogChanged is not null)
            CatalogChanged?.Invoke(catalogChanged);
        StampChanged?.Invoke(stamp);
        if (requiresAck)
            EnsurePendingResyncAcknowledgement();
    }

    /// <summary>Adopts an authoritative host snapshot cursor (for example from a daemon status
    /// read or a stamped read-model response). A new epoch or catalog generation resets cached and
    /// feed state, raises the matching reset notification and requests a resync acknowledgement
    /// for the adopted cursor; a higher revision within the same epoch and generation advances the
    /// stamp without resetting. Snapshots from an already retired epoch or behind the current
    /// revision/generation are ignored so late responses cannot roll state back.</summary>
    public bool ObserveSnapshot(
        StateCursor cursor,
        string? catalogDigest = null,
        string? trustMode = null,
        string? moduleContractVersion = null)
    {
        ValidateCursor(cursor);
        bool adopted = false;
        bool requiresAck = false;
        bool stampChanged = false;
        CatalogChangedEvent? catalogEvent = null;
        ResyncRequiredEvent? resyncEvent = null;
        StateStamp stamp;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ClassifySnapshotLocked(cursor) != SnapshotApplyResult.Applied)
                return false;
            if (_cursor is null)
            {
                _cursor = cursor;
                _stamp = new StateStamp(cursor.CatalogGeneration, cursor.Revision, cursor.DaemonEpoch);
                stamp = _stamp.Value;
                stampChanged = true;
                adopted = true;
            }
            else
            {
                var previous = _cursor;
                var epochChanged = !string.Equals(
                    previous.DaemonEpoch, cursor.DaemonEpoch, StringComparison.Ordinal);
                var generationChanged = !string.Equals(
                    previous.CatalogGeneration, cursor.CatalogGeneration, StringComparison.Ordinal);
                if (!epochChanged)
                {
                    if (!generationChanged)
                    {
                        _cursor = cursor;
                        _stamp = new StateStamp(
                            cursor.CatalogGeneration,
                            cursor.Revision,
                            cursor.DaemonEpoch);
                        stamp = _stamp.Value;
                        stampChanged = true;
                        adopted = true;
                    }
                    else
                    {
                        _cursor = cursor;
                        _stamp = new StateStamp(
                            cursor.CatalogGeneration,
                            cursor.Revision,
                            cursor.DaemonEpoch);
                        _resetVersion++;
                        stamp = _stamp.Value;
                        stampChanged = true;
                        adopted = true;
                        var now = _options.TimeProvider.GetUtcNow();
                        catalogEvent = new CatalogChangedEvent(
                            cursor.Revision,
                            now,
                            cursor.CatalogGeneration,
                            catalogDigest ?? string.Empty,
                            trustMode ?? string.Empty,
                            moduleContractVersion ?? string.Empty,
                            [])
                        {
                            DaemonEpoch = cursor.DaemonEpoch,
                        };
                        if (_control is not null)
                        {
                            MarkResyncPendingLocked();
                            requiresAck = true;
                        }
                    }
                }
                else
                {
                    RetireEpochLocked(previous.DaemonEpoch);
                    _cursor = cursor;
                    _stamp = new StateStamp(
                        cursor.CatalogGeneration,
                        cursor.Revision,
                        cursor.DaemonEpoch);
                    _resetVersion++;
                    stamp = _stamp.Value;
                    stampChanged = true;
                    adopted = true;
                    var now = _options.TimeProvider.GetUtcNow();
                    resyncEvent = new ResyncRequiredEvent(
                        cursor.Revision,
                        now,
                        StateResyncReasons.EpochChanged)
                    {
                        CatalogGeneration = cursor.CatalogGeneration,
                        DaemonEpoch = cursor.DaemonEpoch,
                    };
                    if (generationChanged)
                    {
                        catalogEvent = new CatalogChangedEvent(
                            cursor.Revision,
                            now,
                            cursor.CatalogGeneration,
                            catalogDigest ?? string.Empty,
                            trustMode ?? string.Empty,
                            moduleContractVersion ?? string.Empty,
                            [])
                        {
                            DaemonEpoch = cursor.DaemonEpoch,
                        };
                    }
                    if (_control is not null)
                    {
                        MarkResyncPendingLocked();
                        requiresAck = true;
                    }
                }
            }
        }

        if (resyncEvent is not null)
            ResyncRequired?.Invoke(resyncEvent);
        if (catalogEvent is not null)
            CatalogChanged?.Invoke(catalogEvent);
        if (stampChanged)
            StampChanged?.Invoke(stamp);
        if (requiresAck)
            EnsurePendingResyncAcknowledgement();
        return adopted;
    }

    /// <summary>Whether a snapshot cursor belongs to a retired epoch or is behind the current
    /// revision/catalog identity and would be rejected by <see cref="ObserveSnapshot"/>.</summary>
    internal bool IsStaleSnapshot(StateCursor cursor)
    {
        ValidateCursor(cursor);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return ClassifySnapshotLocked(cursor) == SnapshotApplyResult.Stale;
        }
    }

    private SnapshotApplyResult ClassifySnapshotLocked(StateCursor cursor)
    {
        if (_cursor is null)
            return SnapshotApplyResult.Applied;
        var previous = _cursor;
        var epochChanged = !string.Equals(
            previous.DaemonEpoch, cursor.DaemonEpoch, StringComparison.Ordinal);
        if (epochChanged)
        {
            return _retiredEpochs.Contains(cursor.DaemonEpoch)
                ? SnapshotApplyResult.Stale
                : SnapshotApplyResult.Applied;
        }
        var generationChanged = !string.Equals(
            previous.CatalogGeneration, cursor.CatalogGeneration, StringComparison.Ordinal);
        if (!generationChanged)
        {
            if (cursor.Revision < previous.Revision)
                return SnapshotApplyResult.Stale;
            return cursor.Revision == previous.Revision
                ? SnapshotApplyResult.Unchanged
                : SnapshotApplyResult.Applied;
        }
        return cursor.Revision <= previous.Revision
            ? SnapshotApplyResult.Stale
            : SnapshotApplyResult.Applied;
    }

    private enum SnapshotApplyResult
    {
        Applied,
        Unchanged,
        Stale,
    }

    /// <summary>Retries acknowledging the pending local resync with the current cursor and epoch.
    /// A successful reply clears the pending marker and records the authoritative reply; failure
    /// records the redacted error and keeps the resync retryable. Cancellation abandons only the
    /// wait and never acknowledges locally.</summary>
    public async Task<AcknowledgeResyncReply?> RetryResyncAcknowledgementAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_control is null)
        {
            lock (_gate)
                ObjectDisposedException.ThrowIf(_disposed, this);
            return null;
        }
        CancellationTokenSource? owned = null;
        TaskCompletionSource<AcknowledgeResyncReply?>? ownedCompletion = null;
        StateCursor cursor = default!;
        long generation = 0;
        Task<AcknowledgeResyncReply?> task;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_resyncAcknowledgmentPending || _cursor is null)
                return _lastAckReply;
            if (_ackInFlight)
            {
                task = _ackTask;
            }
            else
            {
                _ackInFlight = true;
                _ackRetryRequested = false;
                _ackError = null;
                cursor = _cursor;
                generation = _resyncGeneration;
                _ackAttemptGeneration = generation;
                owned = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ackAttemptCts = owned;
                ownedCompletion = new TaskCompletionSource<AcknowledgeResyncReply?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _ackTask = ownedCompletion.Task;
                task = ownedCompletion.Task;
            }
        }

        if (owned is not null)
        {
            _ = RunAckAttemptAsync(cursor, generation, owned, ownedCompletion!);
        }

        var reply = await task.WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (reply is not null)
            return reply;
        ApiError? error;
        lock (_gate)
            error = _ackError;
        if (error is not null)
            throw new ApiException(error);
        return null;
    }

    private void MarkResyncPendingLocked()
    {
        _resyncAcknowledgmentPending = true;
        _resyncGeneration++;
        _ackError = null;
        if (_ackInFlight)
            _ackRetryRequested = true;
    }

    private void EnsurePendingResyncAcknowledgement()
    {
        if (_control is null)
            return;
        StateCursor cursor;
        long generation;
        CancellationTokenSource attempt;
        TaskCompletionSource<AcknowledgeResyncReply?> completion;
        lock (_gate)
        {
            if (_disposed || !_resyncAcknowledgmentPending || _cursor is null)
                return;
            if (_ackInFlight)
            {
                if (_resyncGeneration > _ackAttemptGeneration
                    || _ackAttemptCts?.IsCancellationRequested == true)
                {
                    _ackRetryRequested = true;
                }
                return;
            }
            _ackInFlight = true;
            _ackRetryRequested = false;
            _ackError = null;
            cursor = _cursor;
            generation = _resyncGeneration;
            _ackAttemptGeneration = generation;
            attempt = new CancellationTokenSource();
            _ackAttemptCts = attempt;
            completion = new TaskCompletionSource<AcknowledgeResyncReply?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ackTask = completion.Task;
        }
        _ = RunAckAttemptAsync(cursor, generation, attempt, completion);
    }

    private async Task RunAckAttemptAsync(
        StateCursor cursor,
        long generation,
        CancellationTokenSource attempt,
        TaskCompletionSource<AcknowledgeResyncReply?> completion)
    {
        AcknowledgeResyncReply? reply = null;
        ApiError? failure = null;
        var canceled = false;
        try
        {
            reply = await _control!.AcknowledgeResyncAsync(cursor, attempt.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (ApiException exception)
        {
            failure = ApiRedaction.Redact(exception.Error);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failure = ApiRedaction.Redact(new ApiError(
                DesktopErrorCodes.ResyncAcknowledgementFailed,
                "The resync acknowledgement could not be completed.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                }));
        }

        var notifyAcknowledged = false;
        var notifyFailed = false;
        var retry = false;
        StateStamp? adoptedStamp = null;
        bool disposed;
        lock (_gate)
        {
            disposed = _disposed;
            if (ReferenceEquals(_ackAttemptCts, attempt))
            {
                _ackAttemptCts = null;
                _ackInFlight = false;
            }
            if (reply is not null)
            {
                if (generation > _acknowledgedGeneration)
                    _acknowledgedGeneration = generation;
                _lastAckReply = reply;
                _ackError = null;
                if (_cursor is not null
                    && string.Equals(
                        _cursor.DaemonEpoch,
                        reply.Cursor.DaemonEpoch,
                        StringComparison.Ordinal)
                    && string.Equals(
                        _cursor.CatalogGeneration,
                        reply.Cursor.CatalogGeneration,
                        StringComparison.Ordinal)
                    && reply.Cursor.Revision > _cursor.Revision)
                {
                    _cursor = reply.Cursor;
                    _stamp = new StateStamp(
                        _cursor.CatalogGeneration,
                        _cursor.Revision,
                        _cursor.DaemonEpoch);
                    adoptedStamp = _stamp;
                }
                _resyncAcknowledgmentPending = _resyncGeneration > _acknowledgedGeneration;
                notifyAcknowledged = true;
                if (_resyncAcknowledgmentPending)
                    retry = true;
                else
                    _ackRetryRequested = false;
            }
            else if (failure is not null)
            {
                _ackError = failure;
                notifyFailed = true;
                if (_ackRetryRequested)
                    retry = true;
            }
            else if (canceled && _ackRetryRequested && _runCts is not null)
            {
                retry = true;
            }
            if (retry)
                _ackRetryRequested = false;
        }

        attempt.Dispose();
        completion.TrySetResult(reply);
        if (disposed)
            return;
        if (adoptedStamp is { } adopted)
            StampChanged?.Invoke(adopted);
        if (notifyAcknowledged)
            ResyncAcknowledged?.Invoke(reply!);
        if (notifyFailed)
            ResyncAcknowledgementFailed?.Invoke(failure!);
        if (retry)
            EnsurePendingResyncAcknowledgement();
    }

    private void RetireEpochLocked(string epoch)
    {
        if (string.IsNullOrWhiteSpace(epoch))
            return;
        if (!_retiredEpochs.Add(epoch))
            return;
        _retiredEpochOrder.Enqueue(epoch);
        while (_retiredEpochOrder.Count > MaxRetiredEpochs)
            _retiredEpochs.Remove(_retiredEpochOrder.Dequeue());
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void SetStatus(StateWatchStatus status)
    {
        var changed = false;
        lock (_gate)
        {
            if (_status != status)
            {
                _status = status;
                changed = true;
            }
        }
        if (changed)
            StatusChanged?.Invoke(status);
    }

    private TimeSpan Backoff(int failures)
    {
        var exponent = Math.Min(Math.Max(failures - 1, 0), 30);
        var milliseconds = _options.ReconnectBaseDelay.TotalMilliseconds
            * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, _options.ReconnectMaxDelay.TotalMilliseconds));
    }

    private Task DelayAsync(TimeSpan delay, CancellationToken ct) =>
        delay <= TimeSpan.Zero
            ? Task.CompletedTask
            : Task.Delay(delay, _options.TimeProvider, ct);
}
