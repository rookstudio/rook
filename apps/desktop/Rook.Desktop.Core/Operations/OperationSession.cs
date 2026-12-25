using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.Operations;

/// <summary>One tracked hosted operation. The session replays/tails typed events through the pure
/// reducer, exposes bounded logs and pending prompts, reads the typed outcome only after the
/// terminal event, and never calls <c>OperationHandle.WaitAsync</c> eagerly or cancels host work on
/// disposal.</summary>
public sealed class OperationSession : ObservableObject, IAsyncDisposable
{
    private readonly IApplicationApi _api;
    private readonly OperationBoard _board;
    private readonly OperationBoardOptions _options;
    private Func<CancellationToken, Task<object?>>? _typedOutcomeReader;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _watchCts = new();
    private readonly TaskCompletionSource<OperationViewState> _terminalTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OperationViewState _state;
    private readonly string _title;
    private readonly string _kind;
    private string? _gameId;
    private string? _targetId;
    private readonly DateTimeOffset _createdAt;
    private DateTimeOffset _completedAt;
    private bool _faulted;
    private ApiError? _faultError;
    private CancelResult? _lastCancelResult;
    private object? _typedOutcome;
    private Task? _watchTask;
    private int _finishing;
    private int _outcomeStarted;
    private bool _disposed;

    internal OperationSession(
        IApplicationApi api,
        OperationBoard board,
        string operationId,
        string title,
        string kind,
        string? gameId,
        string? targetId,
        bool alreadyRunning,
        string? idempotencyKey,
        Func<CancellationToken, Task<object?>>? typedOutcomeReader,
        OperationBoardOptions options)
    {
        _api = api;
        _board = board;
        _options = options;
        _typedOutcomeReader = typedOutcomeReader;
        OperationId = operationId;
        _title = title;
        _kind = kind;
        _gameId = gameId;
        _targetId = targetId;
        AlreadyRunning = alreadyRunning;
        IdempotencyKey = idempotencyKey;
        _createdAt = options.TimeProvider.GetUtcNow();
        _state = OperationEventReducer.Initial(operationId);
    }

    /// <summary>Raised after the session state changes.</summary>
    public event Action? Changed;

    /// <summary>Host-issued operation id.</summary>
    public string OperationId { get; }

    /// <summary>Idempotency key used to start this logical action, when started via the board.</summary>
    public string? IdempotencyKey { get; }

    /// <summary>Whether the host reported that the start joined an existing operation.</summary>
    public bool AlreadyRunning { get; }

    /// <summary>Operation title from the host summary when available.</summary>
    public string Title
    {
        get { lock (_gate) return _title; }
    }

    /// <summary>Operation kind token from the host summary when available.</summary>
    public string Kind
    {
        get { lock (_gate) return _kind; }
    }

    /// <summary>Game id reported by the host summary when the operation is scoped to a game.</summary>
    public string? GameId
    {
        get { lock (_gate) return _gameId; }
    }

    /// <summary>Target id reported by the host summary when the operation is scoped to a game
    /// target. It is null for unscoped or game-wide operations.</summary>
    public string? TargetId
    {
        get { lock (_gate) return _targetId; }
    }

    /// <summary>Current immutable reducer snapshot.</summary>
    public OperationViewState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>Latest lifecycle status.</summary>
    public OperationStatus? Status => State.Status;

    /// <summary>Latest progress fraction.</summary>
    public double Fraction => State.Fraction;

    /// <summary>Latest progress stage.</summary>
    public string? Stage => State.Stage;

    /// <summary>Bounded retained logs.</summary>
    public IReadOnlyList<OperationLogEntry> Logs => State.Logs;

    /// <summary>Prompts still requiring an answer.</summary>
    public IReadOnlyList<OperationPrompt> PendingPrompts => State.PendingPrompts;

    /// <summary>Whether the last host summary's pending prompt descriptors were truncated by the
    /// host bounds. Typed hosts also attach a warning diagnostic while this is true.</summary>
    public bool PendingPromptsTruncated => State.PendingPromptsTruncated;

    /// <summary>Bounded informational prompts.</summary>
    public IReadOnlyList<OperationPrompt> InformationalPrompts => State.InformationalPrompts;

    /// <summary>Bounded structured diagnostics.</summary>
    public IReadOnlyList<ApiDiagnostic> Diagnostics => State.Diagnostics;

    /// <summary>Terminal or summary error.</summary>
    public ApiError? Error => State.Error;

    /// <summary>Whether a terminal event has been applied.</summary>
    public bool Finished => State.Finished;

    /// <summary>Whether history was trimmed before this session could replay it.</summary>
    public bool HistoryTruncated => State.HistoryTruncated;

    /// <summary>Whether the watch loop faulted after bounded reconnect attempts.</summary>
    public bool IsFaulted
    {
        get { lock (_gate) return _faulted; }
    }

    /// <summary>The fault that stopped watching, if any.</summary>
    public ApiError? FaultError
    {
        get { lock (_gate) return _faultError; }
    }

    /// <summary>The last explicit cancellation request result, if any.</summary>
    public CancelResult? LastCancelResult
    {
        get { lock (_gate) return _lastCancelResult; }
    }

    /// <summary>Whether the host accepted a cooperative cancellation request and the operation has
    /// not yet reported a terminal state.</summary>
    public bool CancelRequested =>
        LastCancelResult is { Accepted: true } && !Finished && !IsFaulted;

    /// <summary>The decoded typed outcome read after the terminal event, when a result type was
    /// registered by the start/track call.</summary>
    public object? TypedOutcome
    {
        get { lock (_gate) return _typedOutcome; }
    }

    /// <summary>Whether this session still occupies a live watch slot.</summary>
    public bool IsLive => !Finished && !IsFaulted;

    internal bool IsTerminalOrFaulted => Finished || IsFaulted;

    /// <summary>Completion time when known, otherwise the time this client began tracking the operation.</summary>
    public DateTimeOffset RetainedAt
    {
        get { lock (_gate) return _completedAt != default ? _completedAt : _createdAt; }
    }

    /// <summary>Completes when the operation reaches a terminal event or the watcher faults,
    /// including the post-terminal typed outcome read attempt.</summary>
    public Task<OperationViewState> WaitForTerminalAsync(CancellationToken ct = default) =>
        _terminalTcs.Task.WaitAsync(ct);

    internal bool ReconcileSummaryPrompts(OperationSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        bool stateChanged;
        bool metadataChanged;
        lock (_gate)
        {
            metadataChanged = AdoptSummaryMetadataLocked(summary);
            var next = OperationEventReducer.ApplyPendingPrompts(_state, summary, _options.Limits);
            stateChanged = !ReferenceEquals(next, _state);
            if (stateChanged)
                _state = next;
        }
        var queueChanged = SyncPromptQueue(summary.LastSequence);
        if (stateChanged || queueChanged || metadataChanged)
            RaiseChanged();
        return stateChanged || queueChanged || metadataChanged;
    }

    private bool AdoptSummaryMetadataLocked(OperationSummary summary)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(summary.GameId)
            && !string.Equals(_gameId, summary.GameId, StringComparison.Ordinal))
        {
            _gameId = summary.GameId;
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(summary.TargetId)
            && !string.Equals(_targetId, summary.TargetId, StringComparison.Ordinal))
        {
            _targetId = summary.TargetId;
            changed = true;
        }
        return changed;
    }

    /// <summary>Upgrades the session with a typed outcome reader when the session was first
    /// attached without one (for example a summary-first attach). Existing readers are preserved.
    /// </summary>
    internal bool UpgradeTypedOutcomeReader(Func<CancellationToken, Task<object?>> reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        lock (_gate)
        {
            if (_typedOutcomeReader is not null)
                return false;
            _typedOutcomeReader = reader;
            return true;
        }
    }

    internal void Start()
    {
        lock (_gate)
        {
            if (_watchTask is not null)
                return;
            _watchTask = Task.Run(() => WatchAsync(_watchCts.Token), CancellationToken.None);
        }
    }

    /// <summary>Seeds a newly attached session with an already-terminal summary state before it is
    /// published to the board. The session is not live and never opens a watch stream; completion
    /// notifications and the optional typed outcome read run afterwards via
    /// <see cref="CompleteSeededTerminalAsync"/>.</summary>
    internal void SeedTerminalSummaryState(OperationSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        lock (_gate)
        {
            var truncated = summary.LastSequence > 0;
            var diagnostic = truncated
                ? new ApiDiagnostic(
                    DesktopErrorCodes.OperationHistoryTruncated,
                    ApiSeverity.Warning,
                    "Operation history was not replayed for a retained terminal summary; earlier logs and prompts are unavailable.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["operationId"] = OperationId,
                    })
                : null;
            _state = OperationEventReducer.ApplySummary(
                _state,
                summary,
                historyTruncated: truncated,
                diagnostic: diagnostic,
                _options.Limits);
            if (summary.CompletedAt is { } completedAt)
                _completedAt = completedAt;
        }
    }

    internal Task CompleteSeededTerminalAsync(CancellationToken ct) =>
        FinishTerminalAsync(ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task? watch;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            watch = _watchTask;
        }
        _watchCts.Cancel();
        if (watch is not null)
        {
            try
            {
                await watch.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
            }
        }
        _terminalTcs.TrySetCanceled();
        _watchCts.Dispose();
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            long after;
            lock (_gate)
            {
                if (_state.Finished || _faulted)
                    return;
                after = _state.LastSequence;
            }

            try
            {
                var reopen = false;
                await foreach (var evt in _api.WatchOperationAsync(OperationId, after, ct).ConfigureAwait(false))
                {
                    failures = 0;
                    var outcome = await ApplyEventAsync(evt, ct).ConfigureAwait(false);
                    if (outcome == EventOutcome.Finished)
                        return;
                    if (outcome == EventOutcome.Resync)
                    {
                        if (!await RefreshFromSummaryAsync(ct, forceTruncated: true).ConfigureAwait(false))
                            return;
                        reopen = true;
                        break;
                    }
                    if (ct.IsCancellationRequested)
                        return;
                }

                if (ct.IsCancellationRequested)
                    return;
                if (reopen)
                    continue;
                lock (_gate)
                {
                    if (_state.Finished || _faulted)
                        return;
                }
                if (!await RefreshFromSummaryAsync(ct, forceTruncated: false).ConfigureAwait(false))
                    return;
                failures++;
                if (failures > _options.MaxReconnectAttempts)
                {
                    Fault(new ApiError(
                        DesktopErrorCodes.OperationWatchFaulted,
                        "The operation event stream ended before a terminal event."));
                    return;
                }
                await DelayAsync(failures, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.OperationResyncRequired)
            {
                if (!await RefreshFromSummaryAsync(ct, forceTruncated: true).ConfigureAwait(false))
                    return;
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.OperationNotFound)
            {
                Fault(exception.Error);
                return;
            }
            catch (ApiException exception)
            {
                failures++;
                if (failures > _options.MaxReconnectAttempts)
                {
                    Fault(exception.Error);
                    return;
                }
                await DelayAsync(failures, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures++;
                var error = new ApiError(
                    DesktopErrorCodes.OperationWatchFaulted,
                    ApiRedaction.RedactText(exception.Message));
                if (failures > _options.MaxReconnectAttempts)
                {
                    Fault(error);
                    return;
                }
                await DelayAsync(failures, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<EventOutcome> ApplyEventAsync(OperationEvent evt, CancellationToken ct)
    {
        if (!string.Equals(evt.OperationId, OperationId, StringComparison.Ordinal))
            return EventOutcome.Continue;
        OperationViewState next;
        OperationApplyStatus status;
        lock (_gate)
        {
            (next, status) = OperationEventReducer.Reduce(_state, evt, _options.Limits);
            if (status == OperationApplyStatus.Applied)
                _state = next;
        }
        if (status == OperationApplyStatus.Duplicate)
            return EventOutcome.Continue;
        if (status == OperationApplyStatus.ResyncRequired)
            return EventOutcome.Resync;

        RaiseChanged();
        if (evt is OperationPromptEvent promptEvent)
        {
            var pendingPrompt = next.PendingPrompts.FirstOrDefault(prompt =>
                string.Equals(prompt.PromptId, promptEvent.Prompt.PromptId, StringComparison.Ordinal));
            if (pendingPrompt is not null)
            {
                var pending = new PendingPrompt(OperationId, Title, pendingPrompt, evt.Sequence);
                PendingPrompt? queued = null;
                foreach (var item in _board.PromptQueue.Items)
                {
                    if (string.Equals(item.OperationId, OperationId, StringComparison.Ordinal)
                        && string.Equals(
                            item.Prompt.PromptId,
                            pendingPrompt.PromptId,
                            StringComparison.Ordinal))
                    {
                        queued = item;
                        break;
                    }
                }
                if (queued is null)
                {
                    if (_board.PromptQueue.Enqueue(pending))
                        _board.NotifyPromptAvailable(this, pending);
                }
                else if (queued.Prompt != pendingPrompt
                    || !string.Equals(queued.OperationTitle, Title, StringComparison.Ordinal))
                {
                    _board.PromptQueue.Update(queued with
                    {
                        OperationTitle = Title,
                        Prompt = pendingPrompt,
                    });
                }
            }
        }
        if (evt is OperationFinishedEvent)
        {
            await FinishTerminalAsync(ct).ConfigureAwait(false);
            return EventOutcome.Finished;
        }
        return EventOutcome.Continue;
    }

    private async Task<bool> RefreshFromSummaryAsync(CancellationToken ct, bool forceTruncated)
    {
        OperationSummary? summary;
        try
        {
            summary = await _api.GetOperationAsync(OperationId, ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationNotFound)
        {
            Fault(exception.Error);
            return false;
        }
        if (summary is null)
        {
            Fault(new ApiError(
                ApiErrorCodes.OperationNotFound,
                $"Operation '{OperationId}' is not hosted by this runtime."));
            return false;
        }

        var truncated = forceTruncated;
        lock (_gate)
            truncated = truncated || summary.LastSequence > _state.LastSequence;
        ApiDiagnostic? diagnostic = truncated
            ? new ApiDiagnostic(
                DesktopErrorCodes.OperationHistoryTruncated,
                ApiSeverity.Warning,
                "Operation history was trimmed; earlier logs and prompts could not be replayed.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationId"] = OperationId,
                })
            : null;
        await ApplySummaryAsync(summary, truncated, diagnostic, ct).ConfigureAwait(false);
        lock (_gate)
            return !_state.Finished && !_faulted;
    }

    private async Task ApplySummaryAsync(
        OperationSummary summary,
        bool historyTruncated,
        ApiDiagnostic? diagnostic,
        CancellationToken ct)
    {
        bool terminal;
        bool stateChanged;
        bool metadataChanged;
        lock (_gate)
        {
            metadataChanged = AdoptSummaryMetadataLocked(summary);
            var next = OperationEventReducer.ApplySummary(
                _state,
                summary,
                historyTruncated,
                diagnostic,
                _options.Limits);
            stateChanged = !ReferenceEquals(next, _state);
            _state = next;
            terminal = next.Finished;
        }
        var queueChanged = SyncPromptQueue(summary.LastSequence);
        if (stateChanged || queueChanged || metadataChanged)
            RaiseChanged();
        if (terminal)
            await FinishTerminalAsync(ct).ConfigureAwait(false);
    }

    private async Task FinishTerminalAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _finishing, 1) != 0)
            return;
        try
        {
            lock (_gate)
            {
                if (_completedAt == default)
                    _completedAt = _options.TimeProvider.GetUtcNow();
            }
            NotifySafely(() => _board.PromptQueue.RemoveOperation(OperationId));
            RaiseChanged();
            NotifySafely(() => _board.NotifyTerminal(this));
            await TryReadTypedOutcomeAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _terminalTcs.TrySetResult(State);
        }
    }

    private async Task TryReadTypedOutcomeAsync(CancellationToken ct)
    {
        Func<CancellationToken, Task<object?>>? reader;
        lock (_gate)
            reader = _typedOutcomeReader;
        if (reader is null)
            return;
        if (Interlocked.Exchange(ref _outcomeStarted, 1) != 0)
            return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.OutcomeReadTimeout);
            var outcome = await reader(timeout.Token).ConfigureAwait(false);
            if (outcome is not null)
            {
                lock (_gate)
                    _typedOutcome = outcome;
                RaiseChanged();
                return;
            }
            AddOutcomeWarning("The terminal outcome was not retained by the host.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            AddOutcomeWarning("Reading the terminal outcome timed out; the terminal stream event remains authoritative.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (ApiException exception)
        {
            AddOutcomeWarning(
                $"The terminal outcome could not be read ({exception.Error.Code}); the terminal stream event remains authoritative.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AddOutcomeWarning(
                $"The terminal outcome could not be read ({ApiRedaction.RedactText(exception.Message)}); the terminal stream event remains authoritative.");
        }
    }

    private void AddOutcomeWarning(string message)
    {
        bool changed;
        lock (_gate)
        {
            if (_state.Finished)
            {
                _state = OperationEventReducer.AddDiagnostic(
                    _state,
                    new ApiDiagnostic(
                        DesktopErrorCodes.OperationOutcomeUnavailable,
                        ApiSeverity.Warning,
                        message,
                        Details: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["operationId"] = OperationId,
                        }),
                    _options.Limits);
                changed = true;
            }
            else
            {
                changed = false;
            }
        }
        if (changed)
            RaiseChanged();
    }

    internal async Task<PromptAnswerResult> AnswerPromptAsync(
        string promptId,
        PromptAnswer answer,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(promptId);
        ArgumentNullException.ThrowIfNull(answer);
        ct.ThrowIfCancellationRequested();
        OperationPrompt? prompt;
        lock (_gate)
        {
            prompt = _state.PendingPrompts.FirstOrDefault(item =>
                string.Equals(item.PromptId, promptId, StringComparison.Ordinal));
        }
        var normalized = answer with { PromptId = promptId };
        if (prompt is not null)
            ValidateAnswer(prompt, normalized);

        PromptAnswerResult result;
        try
        {
            result = await _api.AnswerPromptAsync(OperationId, normalized, ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (IsPromptGone(exception.Error.Code))
        {
            await RemovePromptAsync(promptId, refreshSummary: true, ct).ConfigureAwait(false);
            throw WithPromptContext(exception, promptId);
        }

        if (result.Accepted)
            await RemovePromptAsync(promptId, refreshSummary: false, ct).ConfigureAwait(false);
        return result;
    }

    internal async Task<CancelResult> RequestCancelAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _api.CancelOperationAsync(OperationId, ct).ConfigureAwait(false);
        lock (_gate)
            _lastCancelResult = result;
        if (result.Accepted)
            ClearPendingPromptsAfterCancel();
        RaiseChanged();
        if (!result.Accepted
            && string.Equals(result.Code, ApiErrorCodes.OperationFinished, StringComparison.Ordinal))
        {
            OperationSummary? summary;
            try
            {
                summary = await _api.GetOperationAsync(OperationId, ct).ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.OperationNotFound)
            {
                Fault(exception.Error);
                return result;
            }
            if (summary is not null && OperationEventReducer.IsTerminal(summary.Status))
                await ApplySummaryAsync(summary, historyTruncated: false, diagnostic: null, ct)
                    .ConfigureAwait(false);
        }
        return result;
    }

    private void ClearPendingPromptsAfterCancel()
    {
        lock (_gate)
            _state = OperationEventReducer.ClearPendingPrompts(_state);
        SyncPromptQueue(0);
    }

    private async Task RemovePromptAsync(string promptId, bool refreshSummary, CancellationToken ct)
    {
        var changed = false;
        lock (_gate)
        {
            var next = OperationEventReducer.RemovePrompt(_state, promptId);
            if (!ReferenceEquals(next, _state))
            {
                _state = next;
                changed = true;
            }
        }
        if (_board.PromptQueue.Remove(OperationId, promptId))
            _board.NotifyPromptResolved(OperationId, promptId);
        if (changed)
            RaiseChanged();
        if (!refreshSummary)
            return;
        OperationSummary? summary;
        try
        {
            summary = await _api.GetOperationAsync(OperationId, ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationNotFound)
        {
            Fault(exception.Error);
            return;
        }
        if (summary is not null && OperationEventReducer.IsTerminal(summary.Status))
            await ApplySummaryAsync(summary, historyTruncated: false, diagnostic: null, ct)
                .ConfigureAwait(false);
    }

    private bool SyncPromptQueue(long sequenceFallback)
    {
        OperationPrompt[] desired;
        string title;
        lock (_gate)
        {
            desired = _state.PendingPrompts.ToArray();
            title = _title;
        }
        var desiredIds = new HashSet<string>(
            desired.Select(item => item.PromptId),
            StringComparer.Ordinal);
        var changed = false;
        foreach (var existing in _board.PromptQueue.Items)
        {
            if (!string.Equals(existing.OperationId, OperationId, StringComparison.Ordinal))
                continue;
            if (!desiredIds.Contains(existing.Prompt.PromptId)
                && _board.PromptQueue.Remove(OperationId, existing.Prompt.PromptId))
            {
                _board.NotifyPromptResolved(OperationId, existing.Prompt.PromptId);
                changed = true;
            }
        }
        foreach (var prompt in desired)
        {
            PendingPrompt? queued = null;
            foreach (var item in _board.PromptQueue.Items)
            {
                if (string.Equals(item.OperationId, OperationId, StringComparison.Ordinal)
                    && string.Equals(item.Prompt.PromptId, prompt.PromptId, StringComparison.Ordinal))
                {
                    queued = item;
                    break;
                }
            }
            if (queued is not null)
            {
                if (_board.PromptQueue.Update(queued with
                {
                    OperationTitle = title,
                    Prompt = prompt,
                }))
                {
                    changed = true;
                }
                continue;
            }
            var pending = new PendingPrompt(OperationId, title, prompt, sequenceFallback);
            if (_board.PromptQueue.Enqueue(pending))
            {
                _board.NotifyPromptAvailable(this, pending);
                changed = true;
            }
        }
        return changed;
    }

    private void Fault(ApiError error)
    {
        lock (_gate)
        {
            if (_state.Finished || _faulted)
                return;
            _faulted = true;
            _faultError = ApiRedaction.Redact(error);
            _state = OperationEventReducer.AddDiagnostic(
                OperationEventReducer.ClearPendingPrompts(_state),
                new ApiDiagnostic(
                    _faultError.Code,
                    ApiSeverity.Error,
                    _faultError.Message,
                    Details: _faultError.Details),
                _options.Limits);
            _completedAt = _options.TimeProvider.GetUtcNow();
        }
        try
        {
            NotifySafely(() => _board.PromptQueue.RemoveOperation(OperationId));
            RaiseChanged();
            NotifySafely(() => _board.NotifyFaulted(this));
        }
        finally
        {
            _terminalTcs.TrySetResult(State);
        }
    }

    private void ValidateAnswer(OperationPrompt prompt, PromptAnswer answer)
    {
        var valid = prompt.Kind switch
        {
            PromptKind.Confirm => answer.Confirmed is not null,
            PromptKind.Select => answer.SelectedIndex is { } index
                && prompt.Options is { Count: > 0 } options
                && index >= 0 && index < options.Count,
            PromptKind.Text => answer.Text is { Length: <= 4096 },
            PromptKind.Secret => answer.Text is { Length: <= 4096 },
            _ => false,
        };
        if (!valid)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.PromptInvalidAnswer,
                "The answer does not satisfy the prompt kind or bounds.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["promptId"] = prompt.PromptId,
                    ["kind"] = prompt.Kind.ToString().ToLowerInvariant(),
                }));
        }
    }

    private static bool IsPromptGone(string code) => code is
        ApiErrorCodes.PromptStale
        or ApiErrorCodes.PromptNotFound
        or ApiErrorCodes.OperationFinished;

    private ApiException WithPromptContext(ApiException exception, string promptId)
    {
        var error = exception.Error;
        var details = error.Details is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(error.Details, StringComparer.Ordinal);
        details["operationId"] = OperationId;
        details["promptId"] = promptId;
        return new ApiException(error with { Details = details });
    }

    private Task DelayAsync(int failures, CancellationToken ct) =>
        Task.Delay(
            ReconnectBackoff.Compute(failures, _options.ReconnectBaseDelay, _options.ReconnectMaxDelay),
            _options.TimeProvider,
            ct);

    private void RaiseChanged()
    {
        NotifySafely(() => OnPropertyChanged(string.Empty));
        NotifySafely(() => Changed?.Invoke());
        NotifySafely(() => _board.NotifySessionChanged(this));
    }

    private static void NotifySafely(Action notify)
    {
        try
        {
            notify();
        }
        catch (Exception)
        {
            // Presenter/board subscribers are external UI bindings; one throwing must not wedge
            // operation state delivery or terminal completion.
        }
    }

    private enum EventOutcome
    {
        Continue,
        Finished,
        Resync,
    }
}
