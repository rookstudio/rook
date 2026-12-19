using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;
using OperationStatusEnum = Re.Application.OperationStatus;

namespace Rook.Desktop.Core.Actions;

/// <summary>Shared surface for actions whose effect runs as a hosted operation on the shared
/// <see cref="OperationBoard"/>. It exposes progress, bounded logs, pending prompts, explicit
/// cancellation and the typed terminal outcome without ever calling <c>OperationHandle.WaitAsync</c>
/// eagerly or cancelling host work on disposal.</summary>
public abstract class OperationActionViewModel<TResult> : ActionViewModelBase
{
    private readonly OperationBoard _board;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private OperationSession? _operation;
    private OperationOutcome<TResult>? _outcome;
    private OperationViewState? _terminalState;
    private ApiDiagnostic? _outcomeWarning;
    private CancelResult? _standaloneCancelResult;
    private string? _operationId;
    private Task _completion = Task.CompletedTask;

    /// <summary>Creates an action over the shared operation board.</summary>
    protected OperationActionViewModel(OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(board);
        _board = board;
    }

    /// <summary>The shared operation board used to track and cancel the action's operation.</summary>
    protected OperationBoard Board => _board;

    /// <summary>Host-issued operation id as soon as a start or attach recorded it.</summary>
    public string? OperationId
    {
        get { lock (_gate) return _operationId; }
    }

    /// <summary>The tracked operation session, or null before tracking attached it.</summary>
    public OperationSession? Operation
    {
        get { lock (_gate) return _operation; }
    }

    /// <summary>Typed terminal outcome read after the operation finished, when available.</summary>
    public OperationOutcome<TResult>? Outcome
    {
        get { lock (_gate) return _outcome; }
    }

    /// <summary>Terminal reducer snapshot after the operation finished or faulted.</summary>
    public OperationViewState? TerminalState
    {
        get { lock (_gate) return _terminalState; }
    }

    /// <summary>Latest operation status from the terminal outcome or tracked session.</summary>
    public OperationStatus? OperationStatus
    {
        get
        {
            lock (_gate)
                return _outcome?.Status ?? _operation?.Status;
        }
    }

    /// <summary>Latest progress fraction reported by the operation, or zero.</summary>
    public double Fraction => Operation?.Fraction ?? 0;

    /// <summary>Latest progress stage label reported by the operation.</summary>
    public string? Stage => Operation?.Stage;

    /// <summary>Bounded retained operation logs.</summary>
    public IReadOnlyList<OperationLogEntry> Logs => Operation?.Logs ?? [];

    /// <summary>Prompts that still require an answer on the tracked operation.</summary>
    public IReadOnlyList<OperationPrompt> PendingPrompts => Operation?.PendingPrompts ?? [];

    /// <summary>Bounded informational prompts from the tracked operation.</summary>
    public IReadOnlyList<OperationPrompt> InformationalPrompts =>
        Operation?.InformationalPrompts ?? [];

    /// <summary>Bounded structured diagnostics from the tracked operation plus an explicit warning
    /// when a terminal typed outcome could not be read by the action fallback.</summary>
    public IReadOnlyList<ApiDiagnostic> Diagnostics
    {
        get
        {
            OperationSession? operation;
            ApiDiagnostic? warning;
            lock (_gate)
            {
                operation = _operation;
                warning = _outcomeWarning;
            }
            var diagnostics = operation?.Diagnostics ?? [];
            if (warning is null
                || diagnostics.Any(item =>
                    string.Equals(item.Code, warning.Code, StringComparison.Ordinal)))
            {
                return diagnostics;
            }
            var combined = new ApiDiagnostic[diagnostics.Count + 1];
            for (var index = 0; index < diagnostics.Count; index++)
                combined[index] = diagnostics[index];
            combined[^1] = warning;
            return combined;
        }
    }

    /// <summary>Terminal stream or summary error from the tracked operation.</summary>
    public ApiError? OperationError => Operation?.Error;

    /// <summary>Whether the host summary clipped pending prompt descriptors.</summary>
    public bool PendingPromptsTruncated => Operation?.PendingPromptsTruncated ?? false;

    /// <summary>Whether earlier operation history was trimmed before attachment.</summary>
    public bool HistoryTruncated => Operation?.HistoryTruncated ?? false;

    /// <summary>Whether the operation event watch faulted after bounded reconnects.</summary>
    public bool IsOperationFaulted => Operation?.IsFaulted ?? false;

    /// <summary>Last explicit cooperative cancellation result for the operation.</summary>
    public CancelResult? LastCancelResult
    {
        get
        {
            OperationSession? operation;
            CancelResult? standalone;
            lock (_gate)
            {
                operation = _operation;
                standalone = _standaloneCancelResult;
            }
            return operation?.LastCancelResult ?? standalone;
        }
    }

    /// <summary>Whether the host accepted cancellation and the operation has not finished.</summary>
    public bool CancelRequested
    {
        get
        {
            OperationSession? operation;
            CancelResult? standalone;
            lock (_gate)
            {
                operation = _operation;
                standalone = _standaloneCancelResult;
            }
            return operation is not null
                ? operation.CancelRequested
                : standalone is { Accepted: true };
        }
    }

    /// <summary>Completes when terminal observation finishes or the action is disposed.</summary>
    public Task Completion
    {
        get { lock (_gate) return _completion; }
    }

    /// <summary>Whether an explicit cancellation request can be sent now.</summary>
    public bool CanCancel
    {
        get
        {
            OperationSession? operation;
            CancelResult? standalone;
            string? operationId;
            lock (_gate)
            {
                operation = _operation;
                standalone = _standaloneCancelResult;
                operationId = _operationId;
            }
            if (IsDisposed)
                return false;
            if (operation is not null)
                return operation is { IsLive: true } && !operation.CancelRequested;
            return Phase == DesktopActionPhase.Failed
                && operationId is not null
                && standalone is not { Accepted: true };
        }
    }

    /// <summary>Whether an operation was ever started or tracked by this action.</summary>
    protected bool HasOperationState
    {
        get
        {
            lock (_gate)
                return _operation is not null
                    || _operationId is not null
                    || _outcome is not null
                    || _terminalState is not null;
        }
    }

    /// <summary>Whether terminal observation already committed an outcome or terminal snapshot.</summary>
    protected bool HasTerminalOperation
    {
        get
        {
            lock (_gate)
                return _outcome is not null || _terminalState is not null;
        }
    }

    /// <summary>Requests cooperative cancellation of the tracked operation. Disposal and
    /// navigation never call this.</summary>
    public async Task<CancelResult?> CancelOperationAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        OperationSession? operation;
        string? operationId;
        lock (_gate)
        {
            operation = _operation;
            operationId = _operationId;
        }
        if (IsDisposed)
            return null;
        if (operation is null)
        {
            if (operationId is null || Phase != DesktopActionPhase.Failed)
                return null;
            try
            {
                var result = await _board.CancelUntrackedAsync(operationId, ct).ConfigureAwait(false);
                lock (_gate)
                    _standaloneCancelResult = result;
                NotifyChanged();
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ApiException exception)
            {
                SetError(ErrorPresenter.Present(exception.Error));
                return null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                SetError(ErrorPresenter.Present(exception));
                return null;
            }
        }
        try
        {
            var result = await _board.CancelAsync(operation.OperationId, ct).ConfigureAwait(false);
            NotifyChanged();
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException exception)
        {
            SetError(ErrorPresenter.Present(exception.Error));
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            SetError(ErrorPresenter.Present(exception));
            return null;
        }
    }

    /// <summary>Records the host operation id before tracking can fail.</summary>
    protected void SetPendingOperationId(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
        {
            if (_operation is not { IsLive: true })
                _operationId = operationId;
        }
    }

    /// <summary>Attaches a tracked session, switches the action to the running phase and starts
    /// observing its terminal completion. Returns false when the action was disposed.</summary>
    protected bool AttachSession(OperationSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (IsDisposed)
            return false;
        lock (_gate)
        {
            if (_operation is not null)
                return ReferenceEquals(_operation, session);
            _operation = session;
            _operationId = session.OperationId;
            _outcomeWarning = null;
            _standaloneCancelResult = null;
        }
        session.Changed += OnSessionChanged;
        UpdateState(DesktopActionPhase.Running, null);
        var completion = ObserveTerminalAsync(session);
        lock (_gate)
        {
            if (ReferenceEquals(_operation, session))
                _completion = completion;
        }
        return true;
    }

    /// <summary>Clears all tracked operation state before planning a fresh logical action. The
    /// caller ensures no live operation is being discarded.</summary>
    protected void ResetOperationState()
    {
        OperationSession? previous;
        lock (_gate)
        {
            previous = _operation;
            _operation = null;
            _operationId = null;
            _outcome = null;
            _terminalState = null;
            _outcomeWarning = null;
            _standaloneCancelResult = null;
            _completion = Task.CompletedTask;
        }
        if (previous is not null)
            previous.Changed -= OnSessionChanged;
    }

    /// <inheritdoc />
    protected override void DisposeCore()
    {
        OperationSession? operation;
        lock (_gate)
        {
            operation = _operation;
            _operation = null;
        }
        if (operation is not null)
            operation.Changed -= OnSessionChanged;
        _lifetime.CancelSafely();
    }

    private void OnSessionChanged()
    {
        if (!IsDisposed)
            NotifyChanged();
    }

    private async Task ObserveTerminalAsync(OperationSession session)
    {
        try
        {
            var final = await session.WaitForTerminalAsync(_lifetime.Token).ConfigureAwait(false);
            var outcome = session.TypedOutcome as OperationOutcome<TResult>;
            ApiDiagnostic? warning = null;
            if (outcome is null && !session.IsFaulted)
            {
                try
                {
                    outcome = await Board.ReadOperationOutcomeAsync<TResult>(
                            session.OperationId,
                            _lifetime.Token)
                        .ConfigureAwait(false);
                    if (outcome is null)
                    {
                        warning = OutcomeWarning(
                            session.OperationId,
                            "The terminal typed outcome was not retained by the host; the terminal stream event remains authoritative.");
                    }
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException)
                {
                    warning = OutcomeWarning(
                        session.OperationId,
                        "Reading the terminal typed outcome timed out; the terminal stream event remains authoritative.");
                }
                catch (ApiException exception)
                {
                    warning = OutcomeWarning(
                        session.OperationId,
                        $"The terminal outcome could not be read ({exception.Error.Code}); the terminal stream event remains authoritative.");
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    warning = OutcomeWarning(
                        session.OperationId,
                        $"The terminal outcome could not be read ({ApiRedaction.RedactText(exception.Message)}); the terminal stream event remains authoritative.");
                }
            }
            bool current;
            lock (_gate)
            {
                current = ReferenceEquals(_operation, session) && !IsDisposed;
                if (current)
                {
                    _outcome = outcome;
                    _terminalState = final;
                    _outcomeWarning = warning;
                }
            }
            if (!current)
                return;
            var phase = TerminalPhase(session, final, outcome);
            var error = TerminalError(session, final, outcome);
            UpdateState(phase, error);
            NotifyChanged();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static ApiDiagnostic OutcomeWarning(string operationId, string message) =>
        new(
            DesktopErrorCodes.OperationOutcomeUnavailable,
            ApiSeverity.Warning,
            ApiRedaction.RedactText(message),
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = operationId,
            });

    private static DesktopActionPhase TerminalPhase(
        OperationSession session,
        OperationViewState final,
        OperationOutcome<TResult>? outcome)
    {
        if (session.IsFaulted)
            return DesktopActionPhase.Failed;
        var status = final.Status ?? outcome?.Status;
        return status switch
        {
            OperationStatusEnum.Succeeded => DesktopActionPhase.Succeeded,
            OperationStatusEnum.Canceled => DesktopActionPhase.Canceled,
            _ => DesktopActionPhase.Failed,
        };
    }

    private static PresentedError? TerminalError(
        OperationSession session,
        OperationViewState final,
        OperationOutcome<TResult>? outcome)
    {
        if (session.IsFaulted)
        {
            return ErrorPresenter.Present(session.FaultError ?? new ApiError(
                DesktopErrorCodes.OperationWatchFaulted,
                "The operation event watch ended before a terminal event."));
        }
        var status = final.Status ?? outcome?.Status;
        var error = session.Error ?? outcome?.Error;
        if (status == OperationStatusEnum.Succeeded)
            return null;
        if (status == OperationStatusEnum.Canceled)
            return error is null ? null : ErrorPresenter.Present(error);
        if (error is not null)
            return ErrorPresenter.Present(error);
        return ErrorPresenter.Present(new ApiError(
            ApiErrorCodes.Failed,
            $"The operation ended with status {status?.ToString() ?? "unknown"}."));
    }
}
