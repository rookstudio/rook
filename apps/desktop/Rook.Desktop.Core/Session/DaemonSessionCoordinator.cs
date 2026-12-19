using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Session;

/// <summary>Explicit client-facing daemon lifecycle state. Unavailable and incompatible endpoints
/// are reported as such; the coordinator never invents a ready or local fallback backend.</summary>
public enum DaemonConnectionState
{
    /// <summary>No probe has run or the session was stopped.</summary>
    Stopped,

    /// <summary>A status/start call is in progress.</summary>
    Connecting,

    /// <summary>The daemon answered with a compatible protocol and is accepting the API surface.</summary>
    Ready,

    /// <summary>The daemon is reachable but draining for an update.</summary>
    Draining,

    /// <summary>The daemon is absent, stopped or refused with a typed error.</summary>
    Unavailable,

    /// <summary>An incompatible or pre-typed daemon must be restarted explicitly by a person.</summary>
    RestartRequired,
}

/// <summary>Policy options for daemon session composition.</summary>
public sealed record DaemonSessionOptions
{
    /// <summary>When true, <see cref="DaemonSessionCoordinator.ConnectAsync"/> tries the
    /// single-flight <see cref="IDaemonControl.EnsureRunningAsync"/> autostart policy after a
    /// missing daemon. Explicit start always remains available.</summary>
    public bool AutoStart { get; init; }

    /// <summary>Clock used for the last observation timestamp.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>Coordinates daemon status/start/restart policy, maps lifecycle outcomes to explicit
/// connection state and restarts the state-watch subscription when a ready daemon epoch changes.
/// It owns no operation ledger and never executes application work locally.</summary>
public sealed class DaemonSessionCoordinator
{
    private readonly IDaemonControl _control;
    private readonly ApplicationStateCoordinator? _state;
    private readonly DaemonSessionOptions _options;
    private readonly object _gate = new();
    private DaemonConnectionState _connection = DaemonConnectionState.Stopped;
    private DaemonClientStatus? _lastStatus;
    private PresentedError? _error;
    private DateTimeOffset _observedAt;

    /// <summary>Creates a session coordinator over the same API/control pair the composition uses.</summary>
    public DaemonSessionCoordinator(
        IApplicationApi api,
        IDaemonControl control,
        ApplicationStateCoordinator? state = null,
        DaemonSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(control);
        Api = api;
        _control = control;
        _state = state;
        _options = options ?? new DaemonSessionOptions();
    }

    /// <summary>The application API peer registered with this session.</summary>
    public IApplicationApi Api { get; }

    /// <summary>The daemon control surface peer registered with this session.</summary>
    public IDaemonControl Control => _control;

    /// <summary>Current explicit connection state.</summary>
    public DaemonConnectionState State
    {
        get { lock (_gate) return _connection; }
    }

    /// <summary>Last status read from the endpoint, or null when the last probe/start failed.</summary>
    public DaemonClientStatus? Status
    {
        get { lock (_gate) return _lastStatus; }
    }

    /// <summary>Presented error for the current unavailable/incompatible state, or null when ready.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Time of the last probe/start observation.</summary>
    public DateTimeOffset ObservedAt
    {
        get { lock (_gate) return _observedAt; }
    }

    /// <summary>Raised after every probe/start result; read the properties for the new snapshot.</summary>
    public event Action? Changed;

    /// <summary>Raised only when the explicit connection state changes.</summary>
    public event Action<DaemonConnectionState>? StateChanged;

    /// <summary>Reads daemon status, maps it to an explicit state and syncs the state subscription.
    /// No daemon is spawned by this method. The Connecting transition is emitted only after the
    /// status is accepted, so a late stale snapshot cannot leave a false Connecting state.</summary>
    public async Task<DaemonConnectionState> ProbeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var current = State;
        var enterConnecting = current is DaemonConnectionState.Stopped
            or DaemonConnectionState.Unavailable
            or DaemonConnectionState.RestartRequired;
        var result = await ProbeCoreAsync(enterConnecting, ct).ConfigureAwait(false);
        return result.State;
    }

    /// <summary>Connects to the daemon and, only when <see cref="DaemonSessionOptions.AutoStart"/> is
    /// enabled, runs the single-flight autostart policy after a missing daemon.</summary>
    public async Task<DaemonConnectionState> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var result = await ProbeCoreAsync(enterConnecting: true, ct).ConfigureAwait(false);
        if (!result.StaleRejected
            && _options.AutoStart
            && result.State == DaemonConnectionState.Unavailable)
        {
            return await EnsureRunningAsync(ct).ConfigureAwait(false);
        }
        return result.State;
    }

    /// <summary>Explicitly starts the daemon through the control surface, then re-probes status.
    /// A restart-required endpoint is reported and never stopped or restarted implicitly; call
    /// <see cref="RestartAsync"/> for an explicit safe restart.</summary>
    public Task<DaemonConnectionState> StartAsync(CancellationToken ct = default) =>
        RunLifecycleAsync(_control.StartAsync, ct);

    /// <summary>Runs the control surface's single-flight ensure-running policy, then re-probes
    /// status. A launched process that does not become ready or an already-spent one-shot policy is
    /// reported explicitly instead of being retried silently. This never stops or restarts an
    /// existing daemon.</summary>
    public Task<DaemonConnectionState> EnsureRunningAsync(CancellationToken ct = default) =>
        RunLifecycleAsync(_control.EnsureRunningAsync, ct);

    /// <summary>Explicitly restarts the daemon for a user-requested restart or a
    /// restart-required/unavailable endpoint. It performs a graceful stop through
    /// <see cref="IDaemonControl.StopAsync"/> with <c>cancelActive: false</c>, starts the daemon
    /// again through <see cref="IDaemonControl.StartAsync"/> and re-probes/synchronizes state.
    /// Stop, start, no-launcher and incompatible outcomes are returned as explicit typed states
    /// and presented errors without loops or implicit retries. Normal start/ensure/probe flows
    /// never call this method.</summary>
    public async Task<DaemonConnectionState> RestartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SetState(DaemonConnectionState.Connecting);
        DaemonLifecycle stopped;
        try
        {
            stopped = await _control.StopAsync(
                graceSeconds: 10,
                cancelActive: false,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException exception)
        {
            return ApplyRestartStopException(exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ApplyRestartStopFailure(new ApiError(
                DaemonErrorCodes.Unavailable,
                "The daemon could not be stopped for an explicit restart.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                }));
        }

        if (stopped is not (DaemonLifecycle.Stopped or DaemonLifecycle.Signalled or DaemonLifecycle.NotRunning))
            return ApplyRestartStopFailure(stopped);

        return await RunLifecycleAsync(_control.StartAsync, ct).ConfigureAwait(false);
    }

    private async Task<DaemonConnectionState> RunLifecycleAsync(
        Func<CancellationToken, Task<DaemonLifecycle>> action,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var previousOutcome = CaptureOutcome();
        DaemonLifecycle lifecycle;
        try
        {
            lifecycle = await action(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException exception)
        {
            SetState(DaemonConnectionState.Connecting);
            var next = IsRestartCode(exception.Error.Code)
                ? DaemonConnectionState.RestartRequired
                : DaemonConnectionState.Unavailable;
            ApplyOutcome(next, null, ErrorPresenter.Present(exception));
            return next;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            SetState(DaemonConnectionState.Connecting);
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reason"] = ApiRedaction.RedactText(exception.Message),
            };
            ApplyOutcome(
                DaemonConnectionState.Unavailable,
                null,
                ErrorPresenter.Present(new ApiError(
                    DaemonErrorCodes.Unavailable,
                    "The daemon could not be started.",
                    details)));
            return DaemonConnectionState.Unavailable;
        }

        if (lifecycle is DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning)
        {
            var probe = await ProbeCoreAsync(enterConnecting: true, ct).ConfigureAwait(false);
            if (probe.StaleRejected)
            {
                RestoreOutcome(previousOutcome);
                return previousOutcome.State;
            }
            return probe.State;
        }

        SetState(DaemonConnectionState.Connecting);
        switch (lifecycle)
        {
            case DaemonLifecycle.RestartRequired:
                ApplyOutcome(
                    DaemonConnectionState.RestartRequired,
                    null,
                    ErrorPresenter.Present(new ApiError(
                        DaemonErrorCodes.RestartRequired,
                        "The daemon endpoint is incompatible and must be restarted explicitly.")));
                return DaemonConnectionState.RestartRequired;
            case DaemonLifecycle.StartTimedOut:
                ApplyOutcome(
                    DaemonConnectionState.Unavailable,
                    null,
                    ErrorPresenter.Present(new ApiError(
                        DaemonErrorCodes.Unavailable,
                        "The daemon did not become ready before the start timeout.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["reason"] = "start-timeout",
                        })));
                return DaemonConnectionState.Unavailable;
            case DaemonLifecycle.NotRunning:
                ApplyOutcome(
                    DaemonConnectionState.Unavailable,
                    null,
                    ErrorPresenter.Present(new ApiError(
                        DaemonErrorCodes.Unavailable,
                        "The daemon is not running and could not be started.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["reason"] = "not-running",
                        })));
                return DaemonConnectionState.Unavailable;
            default:
                ApplyOutcome(
                    DaemonConnectionState.Unavailable,
                    null,
                    ErrorPresenter.Present(new ApiError(
                        DaemonErrorCodes.Unavailable,
                        "The daemon is not running.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["lifecycle"] = lifecycle.ToString(),
                        })));
                return DaemonConnectionState.Unavailable;
        }
    }

    private async Task<(DaemonConnectionState State, bool StaleRejected)> ProbeCoreAsync(
        bool enterConnecting,
        CancellationToken ct)
    {
        DaemonConnectionState target;
        DaemonClientStatus? status = null;
        PresentedError? error;
        try
        {
            status = await _control.GetStatusAsync(ct).ConfigureAwait(false);
            if (status.IncompatibleReason is { } incompatible)
            {
                if (IsRestartCode(incompatible))
                {
                    target = DaemonConnectionState.RestartRequired;
                    error = ErrorPresenter.Present(new ApiError(
                        incompatible,
                        "The daemon endpoint answered with an incompatible protocol; restart the daemon.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["endpoint"] = status.Endpoint,
                        }));
                }
                else
                {
                    target = DaemonConnectionState.Unavailable;
                    error = ErrorPresenter.Present(new ApiError(
                        incompatible,
                        "The daemon endpoint refused the typed handshake.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["endpoint"] = status.Endpoint,
                        }));
                }
            }
            else if (status.Running && status.Snapshot is { } runningSnapshot)
            {
                target = runningSnapshot.Draining
                    ? DaemonConnectionState.Draining
                    : DaemonConnectionState.Ready;
                error = null;
            }
            else
            {
                target = DaemonConnectionState.Unavailable;
                error = ErrorPresenter.Present(new ApiError(
                    DaemonErrorCodes.Unavailable,
                    "The Rook daemon is not running.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["endpoint"] = status.Endpoint,
                        ["listening"] = status.Listening ? "true" : "false",
                        ["compatible"] = status.Compatible ? "true" : "false",
                        ["pidAlive"] = status.PidAlive ? "true" : "false",
                    }));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException exception)
        {
            target = IsRestartCode(exception.Error.Code)
                ? DaemonConnectionState.RestartRequired
                : DaemonConnectionState.Unavailable;
            status = null;
            error = ErrorPresenter.Present(exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            target = DaemonConnectionState.Unavailable;
            status = null;
            error = ErrorPresenter.Present(new ApiError(
                DaemonErrorCodes.Unavailable,
                "The daemon status could not be read.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                }));
        }

        if (target is DaemonConnectionState.Ready or DaemonConnectionState.Draining
            && status?.Snapshot is { } candidateSnapshot
            && _state is not null
            && _state.IsStaleSnapshot(new StateCursor(
                candidateSnapshot.StateRevision,
                candidateSnapshot.CatalogGeneration,
                candidateSnapshot.DaemonEpoch)))
        {
            return (State, true);
        }

        if (enterConnecting)
            SetState(DaemonConnectionState.Connecting);
        var previousState = State;
        var previousEpoch = Status?.Snapshot?.DaemonEpoch;
        if (target is not (DaemonConnectionState.Ready or DaemonConnectionState.Draining)
            || _state is null
            || status?.Snapshot is not { } statusSnapshot)
        {
            ApplyOutcome(target, status, error);
            return (target, false);
        }

        var epoch = statusSnapshot.DaemonEpoch;
        var stateStamp = _state.CurrentStamp;
        var epochDiffersFromState = stateStamp is { } currentStamp
            && !string.Equals(currentStamp.DaemonEpoch, epoch, StringComparison.Ordinal);
        var generationDiffersFromState = stateStamp is { } existingStamp
            && !string.Equals(
                existingStamp.CatalogGeneration,
                statusSnapshot.CatalogGeneration,
                StringComparison.Ordinal);
        var shouldSync = _state.Status is StateWatchStatus.Stopped or StateWatchStatus.Faulted
            || previousState is not (DaemonConnectionState.Ready or DaemonConnectionState.Draining)
            || !string.Equals(previousEpoch, epoch, StringComparison.Ordinal)
            || epochDiffersFromState
            || generationDiffersFromState;
        if (shouldSync)
        {
            try
            {
                if (_state.Status == StateWatchStatus.Stopped && stateStamp is null)
                {
                    await _state.StartAsync(ct).ConfigureAwait(false);
                }
                else if (epochDiffersFromState || generationDiffersFromState)
                {
                    await _state.RestartAsync(
                        new StateCursor(
                            statusSnapshot.StateRevision,
                            statusSnapshot.CatalogGeneration,
                            statusSnapshot.DaemonEpoch),
                        ct).ConfigureAwait(false);
                }
                else if (_state.Status == StateWatchStatus.Stopped)
                {
                    await _state.StartAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await _state.RestartAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ApiException exception)
            {
                var failed = IsRestartCode(exception.Error.Code)
                    ? DaemonConnectionState.RestartRequired
                    : DaemonConnectionState.Unavailable;
                ApplyOutcome(failed, status, ErrorPresenter.Present(exception));
                return (failed, false);
            }
        }
        ApplyOutcome(target, status, error);
        return (target, false);
    }

    private DaemonConnectionState ApplyRestartStopException(ApiException exception)
    {
        var failed = IsRestartCode(exception.Error.Code)
            ? DaemonConnectionState.RestartRequired
            : DaemonConnectionState.Unavailable;
        ApplyOutcome(failed, null, ErrorPresenter.Present(exception));
        return failed;
    }

    private DaemonConnectionState ApplyRestartStopFailure(DaemonLifecycle lifecycle)
    {
        var restartRequired = lifecycle == DaemonLifecycle.RestartRequired;
        return ApplyRestartStopFailure(new ApiError(
            restartRequired ? DaemonErrorCodes.RestartRequired : DaemonErrorCodes.Unavailable,
            restartRequired
                ? "The daemon could not be stopped automatically because the endpoint requires a manual restart."
                : "The daemon could not be stopped safely for an explicit restart.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reason"] = "stop-failed",
                ["lifecycle"] = LifecycleToken(lifecycle),
            }));
    }

    private DaemonConnectionState ApplyRestartStopFailure(ApiError error)
    {
        var failed = error.Code == DaemonErrorCodes.RestartRequired
            || IsRestartCode(error.Code)
            ? DaemonConnectionState.RestartRequired
            : DaemonConnectionState.Unavailable;
        ApplyOutcome(failed, null, ErrorPresenter.Present(error));
        return failed;
    }

    private static string LifecycleToken(DaemonLifecycle lifecycle) => lifecycle switch
    {
        DaemonLifecycle.AlreadyRunning => "already-running",
        DaemonLifecycle.Started => "started",
        DaemonLifecycle.StartTimedOut => "start-timeout",
        DaemonLifecycle.NotRunning => "not-running",
        DaemonLifecycle.Stopped => "stopped",
        DaemonLifecycle.Signalled => "signalled",
        DaemonLifecycle.StalePid => "stale-pid",
        DaemonLifecycle.RestartRequired => "restart-required",
        _ => "unknown",
    };

    private void SetState(DaemonConnectionState state) =>
        ApplyOutcome(state, Status, state == DaemonConnectionState.Connecting ? null : Error);

    private DaemonConnectionState ApplyOutcome(
        DaemonConnectionState state,
        DaemonClientStatus? status,
        PresentedError? error)
    {
        DaemonConnectionState previous;
        lock (_gate)
        {
            previous = _connection;
            _connection = state;
            _lastStatus = status;
            _error = error;
            _observedAt = _options.TimeProvider.GetUtcNow();
        }
        if (previous != state)
            StateChanged?.Invoke(state);
        Changed?.Invoke();
        return previous;
    }

    private ConnectionOutcome CaptureOutcome()
    {
        lock (_gate)
            return new ConnectionOutcome(_connection, _lastStatus, _error, _observedAt);
    }

    private void RestoreOutcome(ConnectionOutcome outcome)
    {
        DaemonConnectionState previous;
        lock (_gate)
        {
            if (_connection == outcome.State
                && ReferenceEquals(_lastStatus, outcome.Status)
                && ReferenceEquals(_error, outcome.Error)
                && _observedAt == outcome.ObservedAt)
            {
                return;
            }
            previous = _connection;
            _connection = outcome.State;
            _lastStatus = outcome.Status;
            _error = outcome.Error;
            _observedAt = outcome.ObservedAt;
        }
        if (previous != outcome.State)
            StateChanged?.Invoke(outcome.State);
        Changed?.Invoke();
    }

    private readonly record struct ConnectionOutcome(
        DaemonConnectionState State,
        DaemonClientStatus? Status,
        PresentedError? Error,
        DateTimeOffset ObservedAt);

    private static bool IsRestartCode(string code) => code is
        DaemonErrorCodes.RestartRequired
        or DaemonErrorCodes.ProtocolMismatch
        or DaemonErrorCodes.ApiIncompatible
        or DaemonErrorCodes.CapabilityUnsupported
        or DaemonErrorCodes.ModuleContractMismatch;
}
