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
    private readonly IApplicationApi _api;
    private readonly IDaemonControl? _control;
    private readonly IDesktopResyncControl? _resync;
    private readonly ApplicationStateCoordinatorOptions _options;
    private readonly StateQuery? _filter;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private StateCursor? _cursor;
    private StateStamp? _stamp;
    private StateWatchStatus _status = StateWatchStatus.Stopped;
    private ApiError? _lastFault;
    private long _resetVersion;
    private CancellationTokenSource? _runCts;
    private Task? _loop;
    private bool _disposed;

    /// <summary>Creates a coordinator over a host API and optional daemon control/resync seam. When
    /// <paramref name="initialCursor"/> is omitted, <see cref="StartAsync"/> resolves the cursor
    /// from a running daemon status snapshot.</summary>
    public ApplicationStateCoordinator(
        IApplicationApi api,
        IDaemonControl? control = null,
        IDesktopResyncControl? resync = null,
        ApplicationStateCoordinatorOptions? options = null,
        StateCursor? initialCursor = null,
        StateQuery? filter = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _control = control;
        _resync = resync;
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
        Task? loop;
        lock (_gate)
        {
            cts = _runCts;
            loop = _loop;
            _runCts = null;
            _loop = null;
        }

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
    /// knows the current host stamp (for example an in-process runtime or a fresh status read).</summary>
    public async Task RestartAsync(StateCursor cursor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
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
        ArgumentNullException.ThrowIfNull(cursor);
        if (string.IsNullOrWhiteSpace(cursor.CatalogGeneration))
            throw new ArgumentException("CatalogGeneration is required.", nameof(cursor));
        if (string.IsNullOrWhiteSpace(cursor.DaemonEpoch))
            throw new ArgumentException("DaemonEpoch is required.", nameof(cursor));
        lock (_gate)
        {
            _cursor = cursor;
            _stamp = new StateStamp(cursor.CatalogGeneration, cursor.Revision, cursor.DaemonEpoch);
        }
    }

    private async Task WatchLoopAsync(CancellationToken ct)
    {
        var failures = 0;
        var pendingConnected = true;
        try
        {
            while (!ct.IsCancellationRequested)
            {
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
        bool epochChanged;
        bool generationChanged;
        lock (_gate)
        {
            if (_cursor is null)
                return;
            var previousEpoch = _cursor.DaemonEpoch;
            var epoch = evt.DaemonEpoch ?? previousEpoch;
            epochChanged = !string.Equals(epoch, previousEpoch, StringComparison.Ordinal);
            var revision = epochChanged ? evt.Revision : Math.Max(_cursor.Revision, evt.Revision);
            var generation = evt switch
            {
                CatalogChangedEvent catalog => catalog.CatalogGeneration,
                ResyncRequiredEvent { CatalogGeneration: { } resyncGeneration } => resyncGeneration,
                _ => _cursor.CatalogGeneration,
            };
            generationChanged = !string.Equals(
                generation, _cursor.CatalogGeneration, StringComparison.Ordinal);
            _cursor = new StateCursor(revision, generation, epoch);
            _stamp = new StateStamp(generation, revision, epoch);
            if (evt is ResyncRequiredEvent or CatalogChangedEvent || epochChanged || generationChanged)
                _resetVersion++;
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
        StampChanged?.Invoke(stamp);
        if (evt is ResyncRequiredEvent)
            _resync?.AcknowledgeResync();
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
