using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Diagnostics;

/// <summary>Toolkit-neutral read-only instance diagnostics surface. It shows the persisted
/// last-session snapshot immediately when a target is selected, runs bounded on-demand
/// diagnostics, and reads bounded redacted tails of declared log sources. Every request carries a
/// generation and cancellation guard so a superseded or disposed view cannot commit stale data.
/// It never mutates, grants consent, uploads or reaches the network.</summary>
public sealed class InstanceDiagnosticsViewModel : ObservableObject, IDisposable
{
    /// <summary>Default tail lines for on-demand diagnostics and log reads.</summary>
    public const int DefaultTailLines = 200;

    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly object _gate = new();
    private string? _gameId;
    private string? _instanceId;
    private InstanceDiagnosticsReport? _report;
    private PresentedError? _error;
    private bool _hasLoaded;
    private bool _isLoading;
    private long _generation;
    private CancellationTokenSource? _cts;
    private string? _selectedSourceId;
    private InstanceLogTail? _log;
    private PresentedError? _logError;
    private bool _isLoadingLog;
    private bool _hasLoadedLog;
    private long _logGeneration;
    private CancellationTokenSource? _logCts;
    private bool _stateStale;
    private string? _stateStaleReason;
    private bool _disposed;

    /// <summary>Creates the diagnostics surface over the typed application API and optional state
    /// coordinator. State events only mark a loaded report stale; they never mutate target state
    /// or automatically issue a request.</summary>
    public InstanceDiagnosticsViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _state = state;
        if (state is not null)
        {
            state.CatalogChanged += OnCatalogChanged;
            state.ResyncRequired += OnResyncRequired;
            state.DomainInvalidated += OnDomainInvalidated;
        }
    }

    /// <summary>Raised after any observable diagnostics state changes.</summary>
    public event Action? Changed;

    /// <summary>Current target game id, or null when no target is selected.</summary>
    public string? GameId
    {
        get { lock (_gate) return _gameId; }
    }

    /// <summary>Current target instance id, or null when no target is selected.</summary>
    public string? InstanceId
    {
        get { lock (_gate) return _instanceId; }
    }

    /// <summary>Whether a game and instance are selected.</summary>
    public bool HasTarget
    {
        get { lock (_gate) return _gameId is not null && _instanceId is not null; }
    }

    /// <summary>Last committed report (current or last-run), or null before load or after a
    /// failure with no prior report.</summary>
    public InstanceDiagnosticsReport? Report
    {
        get { lock (_gate) return _report; }
    }

    /// <summary>All findings in the last report.</summary>
    public IReadOnlyList<InstanceDiagnosticFinding> Findings =>
        Report?.Findings ?? [];

    /// <summary>Error-severity findings in the last report.</summary>
    public IReadOnlyList<InstanceDiagnosticFinding> Errors =>
        Findings.Where(finding => finding.Severity == ApiSeverity.Error).ToArray();

    /// <summary>Warning-severity findings in the last report.</summary>
    public IReadOnlyList<InstanceDiagnosticFinding> WarningFindings =>
        Findings.Where(finding => finding.Severity == ApiSeverity.Warning).ToArray();

    /// <summary>Informational findings in the last report.</summary>
    public IReadOnlyList<InstanceDiagnosticFinding> Info =>
        Findings.Where(finding => finding.Severity == ApiSeverity.Info).ToArray();

    /// <summary>Report warnings, such as skipped sources or bounded reads.</summary>
    public IReadOnlyList<string> Warnings => Report?.Warnings ?? [];

    /// <summary>Declared diagnostic sources from the last report.</summary>
    public IReadOnlyList<InstanceDiagnosticSource> Sources => Report?.Sources ?? [];

    /// <summary>Selected source id for the bounded log view, or null when none is selected.</summary>
    public string? SelectedSourceId
    {
        get { lock (_gate) return _selectedSourceId; }
    }

    /// <summary>Alias for <see cref="SelectedSourceId"/> used by log selectors.</summary>
    public string? SourceId => SelectedSourceId;

    /// <summary>The selected source view from the last report, or null.</summary>
    public InstanceDiagnosticSource? SelectedSource
    {
        get
        {
            lock (_gate)
            {
                if (_selectedSourceId is null || _report is null)
                    return null;
                return _report.Sources.FirstOrDefault(source =>
                    string.Equals(source.Id, _selectedSourceId, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Bounded log lines from the last successful log read.</summary>
    public IReadOnlyList<InstanceLogLine> LogLines => Log?.Lines ?? [];

    /// <summary>Last committed log tail, or null before a read or after an invalidation.</summary>
    public InstanceLogTail? Log
    {
        get { lock (_gate) return _log; }
    }

    /// <summary>Warnings from the last log read.</summary>
    public IReadOnlyList<string> LogWarnings => Log?.Warnings ?? [];

    /// <summary>Whether the last report was truncated by host bounds.</summary>
    public bool Truncated => Report?.Truncated ?? false;

    /// <summary>Whether the last log tail was truncated by host bounds.</summary>
    public bool LogTruncated => Log?.Truncated ?? false;

    /// <summary>Whether a report or last-run read is in flight.</summary>
    public bool IsLoading
    {
        get { lock (_gate) return _isLoading; }
    }

    /// <summary>Whether a log read is in flight.</summary>
    public bool IsLoadingLog
    {
        get { lock (_gate) return _isLoadingLog; }
    }

    /// <summary>Whether a request for the current target completed (with or without a report).</summary>
    public bool HasLoaded
    {
        get { lock (_gate) return _hasLoaded; }
    }

    /// <summary>Whether a log read completed for the current target and source.</summary>
    public bool HasLoadedLog
    {
        get { lock (_gate) return _hasLoadedLog; }
    }

    /// <summary>Whether the displayed report is stale, either because the host reports a changed
    /// rule catalog digest or because a state event invalidated the displayed read.</summary>
    public bool IsStale
    {
        get
        {
            lock (_gate)
                return _stateStale || _report?.Stale == true;
        }
    }

    /// <summary>Stable stale reason token (for example <c>rules.changed</c> or
    /// <c>state.changed</c>), or null when the report is fresh.</summary>
    public string? StaleReason
    {
        get
        {
            lock (_gate)
                return _stateStale ? _stateStaleReason : _report?.StaleReason;
        }
    }

    /// <summary>Session id carried by a persisted last-run snapshot.</summary>
    public string? SessionId => Report?.SessionId;

    /// <summary>Exit code carried by a persisted last-run snapshot.</summary>
    public int? ExitCode => Report?.ExitCode;

    /// <summary>Whether the displayed report came from the persisted last-run snapshot.</summary>
    public bool FromLastRun => Report?.FromLastRun ?? false;

    /// <summary>Whether diagnostics is unavailable for this host or game (missing capability or
    /// no installed game exposes diagnostics).</summary>
    public bool CapabilityUnavailable
    {
        get
        {
            lock (_gate)
                return IsCapabilityUnavailableCode(_error?.Code)
                    || IsCapabilityUnavailableCode(_logError?.Code);
        }
    }

    /// <summary>Last presented report or last-run read error, or null.</summary>
    public PresentedError? ReportError
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Last presented request error (report or log), or null.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _logError ?? _error; }
    }

    /// <summary>Last presented log-read error, or null.</summary>
    public PresentedError? LogError
    {
        get { lock (_gate) return _logError; }
    }

    /// <summary>Whether a refresh can be requested now.</summary>
    public bool CanRefresh
    {
        get
        {
            lock (_gate)
                return !_disposed && !_isLoading && _gameId is not null && _instanceId is not null;
        }
    }

    /// <summary>Whether the selected source log can be read now.</summary>
    public bool CanReadLog
    {
        get
        {
            lock (_gate)
            {
                return !_disposed
                    && !_isLoadingLog
                    && _gameId is not null
                    && _instanceId is not null
                    && _selectedSourceId is not null;
            }
        }
    }

    /// <summary>Selects a target. Clears report, log and errors immediately; when both ids are
    /// present it starts a cheap read of the persisted last-session snapshot. Changing target
    /// cancels in-flight work from the previous target.</summary>
    public void SetTarget(string? gameId, string? instanceId)
    {
        var reset = BeginSetTarget(gameId, instanceId, CancellationToken.None);
        if (!reset.Changed)
            return;
        RaiseChanged();
        if (reset.Cts is not null)
            _ = LoadLastObservedAsync(reset);
    }

    /// <summary>Selects a target and awaits the cheap persisted last-run read. Target clearing is
    /// immediate and completes without an API call.</summary>
    public async Task SetTargetAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        var reset = BeginSetTarget(gameId, instanceId, ct);
        if (!reset.Changed)
            return;
        RaiseChanged();
        if (reset.Cts is null)
            return;
        await LoadLastCoreAsync(reset, ct).ConfigureAwait(false);
    }

    /// <summary>Runs an on-demand diagnostics query for the current target. A newer request
    /// supersedes an older one; the previous report is preserved on failure while the presented
    /// error is updated. Never persists a snapshot.</summary>
    public async Task<InstanceDiagnosticsReport?> RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string gameId;
        string instanceId;
        CancellationTokenSource cts;
        CancellationTokenSource? previous;
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_gameId is null || _instanceId is null)
                return null;
            gameId = _gameId;
            instanceId = _instanceId;
            previous = _cts;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _cts = cts;
            _generation++;
            generation = _generation;
            _isLoading = true;
            _error = null;
        }
        previous.CancelSafely();
        RaiseChanged();
        try
        {
            var report = await _api
                .QueryInstanceDiagnosticsAsync(
                    new InstanceDiagnosticsQuery(
                        gameId,
                        instanceId,
                        SourceId: null,
                        TailLines: DefaultTailLines),
                    cts.Token)
                .ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            var committed = CommitReport(report, generation, cts, out var cancelledLog);
            cancelledLog.CancelSafely();
            if (committed)
            {
                RaiseChanged();
                return report;
            }
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FinishReportCancelled(generation, cts);
            throw;
        }
        catch (OperationCanceledException)
        {
            FinishReportCancelled(generation, cts);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FinishReportFailed(generation, cts, exception);
            return null;
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// <summary>Selects a declared source id from the last report, clearing any loaded log if the
    /// selection changed. An unknown id clears the selection.</summary>
    public void SelectSource(string? sourceId)
    {
        CancellationTokenSource? logCts;
        bool changed;
        lock (_gate)
        {
            if (_disposed)
                return;
            string? next = null;
            if (!string.IsNullOrWhiteSpace(sourceId) && _report is not null)
            {
                next = _report.Sources
                    .FirstOrDefault(source =>
                        string.Equals(source.Id, sourceId.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?.Id;
            }
            changed = !string.Equals(_selectedSourceId, next, StringComparison.Ordinal);
            if (!changed)
                return;
            _selectedSourceId = next;
            logCts = _logCts;
            _logCts = null;
            _logGeneration++;
            _log = null;
            _logError = null;
            _isLoadingLog = false;
            _hasLoadedLog = false;
        }
        logCts.CancelSafely();
        RaiseChanged();
    }

    /// <summary>Reads a bounded redacted tail of the selected declared source. A newer read
    /// supersedes an older one; the previous log is preserved on failure.</summary>
    public async Task<InstanceLogTail?> ReadSelectedLogAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string gameId;
        string instanceId;
        string sourceId;
        CancellationTokenSource cts;
        CancellationTokenSource? previous;
        long generation;
        var logGeneration = 0L;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_gameId is null || _instanceId is null || _selectedSourceId is null)
                return null;
            gameId = _gameId;
            instanceId = _instanceId;
            sourceId = _selectedSourceId;
            previous = _logCts;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _logCts = cts;
            _logGeneration++;
            generation = _logGeneration;
            _isLoadingLog = true;
            _logError = null;
        }
        previous.CancelSafely();
        RaiseChanged();
        try
        {
            var tail = await _api
                .ReadInstanceLogAsync(
                    new InstanceLogQuery(
                        gameId,
                        instanceId,
                        sourceId,
                        DefaultTailLines),
                    cts.Token)
                .ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            bool current;
            lock (_gate)
            {
                logGeneration = _logGeneration;
                current = !_disposed
                    && generation == logGeneration
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    && string.Equals(_instanceId, instanceId, StringComparison.Ordinal)
                    && string.Equals(_selectedSourceId, sourceId, StringComparison.Ordinal)
                    && ReferenceEquals(_logCts, cts);
                if (current)
                {
                    _log = tail;
                    _logError = null;
                    _hasLoadedLog = true;
                    _isLoadingLog = false;
                    _logCts = null;
                }
            }
            if (current)
            {
                RaiseChanged();
                return tail;
            }
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FinishLogCancelled(generation, cts);
            throw;
        }
        catch (OperationCanceledException)
        {
            FinishLogCancelled(generation, cts);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FinishLogFailed(generation, cts, exception);
            return null;
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? reportCts;
        CancellationTokenSource? logCts;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            reportCts = _cts;
            logCts = _logCts;
            _cts = null;
            _logCts = null;
            _isLoading = false;
            _isLoadingLog = false;
            _generation++;
            _logGeneration++;
        }
        reportCts.CancelSafely();
        logCts.CancelSafely();
        if (_state is not null)
        {
            _state.CatalogChanged -= OnCatalogChanged;
            _state.ResyncRequired -= OnResyncRequired;
            _state.DomainInvalidated -= OnDomainInvalidated;
        }
    }

    private TargetReset BeginSetTarget(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        var nextGame = string.IsNullOrWhiteSpace(gameId) ? null : gameId;
        var nextInstance = string.IsNullOrWhiteSpace(instanceId) ? null : instanceId;
        CancellationTokenSource? reportCts = null;
        CancellationTokenSource? logCts = null;
        bool changed;
        long generation = 0;
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed)
                return new TargetReset(false, 0, null, null, null);
            changed = !string.Equals(_gameId, nextGame, StringComparison.Ordinal)
                || !string.Equals(_instanceId, nextInstance, StringComparison.Ordinal);
            if (!changed)
                return new TargetReset(false, 0, null, null, null);
            reportCts = _cts;
            logCts = _logCts;
            _cts = null;
            _logCts = null;
            _gameId = nextGame;
            _instanceId = nextInstance;
            _generation++;
            generation = _generation;
            _logGeneration++;
            _report = null;
            _error = null;
            _hasLoaded = false;
            _isLoading = false;
            _selectedSourceId = null;
            _log = null;
            _logError = null;
            _isLoadingLog = false;
            _hasLoadedLog = false;
            _stateStale = false;
            _stateStaleReason = null;
            if (nextGame is not null && nextInstance is not null)
            {
                cts = ct.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                    : new CancellationTokenSource();
                _cts = cts;
                _isLoading = true;
            }
        }
        reportCts.CancelSafely();
        logCts.CancelSafely();
        return new TargetReset(
            true,
            generation,
            cts,
            nextGame,
            nextInstance);
    }

    private async Task LoadLastObservedAsync(TargetReset reset)
    {
        try
        {
            await LoadLastCoreAsync(reset, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The observed task maps ordinary failures into PresentedError state.
        }
    }

    private async Task LoadLastCoreAsync(TargetReset reset, CancellationToken ct)
    {
        var cts = reset.Cts!;
        try
        {
            var report = await _api
                .GetLastInstanceDiagnosticsAsync(reset.GameId!, reset.InstanceId!, cts.Token)
                .ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            if (report is null)
            {
                bool current;
                lock (_gate)
                {
                    current = !_disposed
                        && reset.Generation == _generation
                        && ReferenceEquals(_cts, cts);
                    if (current)
                    {
                        _hasLoaded = true;
                        _isLoading = false;
                        _error = null;
                        _cts = null;
                    }
                }
                if (current)
                    RaiseChanged();
                return;
            }
            var committed = CommitReport(report, reset.Generation, cts, out var cancelledLog);
            cancelledLog.CancelSafely();
            if (committed)
                RaiseChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FinishReportCancelled(reset.Generation, cts);
            throw;
        }
        catch (OperationCanceledException)
        {
            FinishReportCancelled(reset.Generation, cts);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FinishReportFailed(reset.Generation, cts, exception);
        }
        finally
        {
            cts.Dispose();
        }
    }

    private bool CommitReport(
        InstanceDiagnosticsReport report,
        long generation,
        CancellationTokenSource cts,
        out CancellationTokenSource? cancelledLog)
    {
        cancelledLog = null;
        lock (_gate)
        {
            if (_disposed
                || generation != _generation
                || !ReferenceEquals(_cts, cts))
            {
                return false;
            }
            _report = report;
            _hasLoaded = true;
            _isLoading = false;
            _error = null;
            _stateStale = false;
            _stateStaleReason = null;
            _cts = null;
            var previous = _selectedSourceId;
            var next = previous is null
                ? null
                : report.Sources
                    .FirstOrDefault(source =>
                        string.Equals(source.Id, previous, StringComparison.Ordinal))
                    ?.Id;
            next ??= report.Sources.FirstOrDefault()?.Id;
            if (!string.Equals(previous, next, StringComparison.Ordinal))
            {
                _selectedSourceId = next;
                cancelledLog = _logCts;
                _logCts = null;
                _logGeneration++;
                _log = null;
                _logError = null;
                _isLoadingLog = false;
                _hasLoadedLog = false;
            }
            return true;
        }
    }

    private void FinishReportCancelled(long generation, CancellationTokenSource cts)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && generation == _generation
                && ReferenceEquals(_cts, cts);
            if (current)
            {
                _isLoading = false;
                _cts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private void FinishReportFailed(
        long generation,
        CancellationTokenSource cts,
        Exception exception)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && generation == _generation
                && ReferenceEquals(_cts, cts);
            if (current)
            {
                _isLoading = false;
                _error = ErrorPresenter.Present(exception);
                _cts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private void FinishLogCancelled(long generation, CancellationTokenSource cts)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && generation == _logGeneration
                && ReferenceEquals(_logCts, cts);
            if (current)
            {
                _isLoadingLog = false;
                _logCts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private void FinishLogFailed(
        long generation,
        CancellationTokenSource cts,
        Exception exception)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && generation == _logGeneration
                && ReferenceEquals(_logCts, cts);
            if (current)
            {
                _isLoadingLog = false;
                _logError = ErrorPresenter.Present(exception);
                _logCts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private void OnCatalogChanged(CatalogChangedEvent _) => MarkStateStale("rules.changed");

    private static bool IsCapabilityUnavailableCode(string? code) =>
        string.Equals(code, ApiErrorCodes.CapabilityUnavailable, StringComparison.Ordinal)
        || string.Equals(code, DiagnosticErrorCodes.NoCapability, StringComparison.Ordinal)
        || string.Equals(code, DaemonErrorCodes.CapabilityUnsupported, StringComparison.Ordinal);

    private void OnResyncRequired(ResyncRequiredEvent _) => MarkStateStale("state.changed");

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        bool matches;
        lock (_gate)
        {
            if (_disposed || _report is null || _gameId is null || _instanceId is null)
                return;
            matches = (change.GameId is null
                    || string.Equals(change.GameId, _gameId, StringComparison.Ordinal))
                && (change.InstanceId is null
                    || string.Equals(change.InstanceId, _instanceId, StringComparison.Ordinal));
        }
        if (matches)
            MarkStateStale("state.changed");
    }

    private void MarkStateStale(string reason)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed || _report is null)
                return;
            changed = !_stateStale || !string.Equals(_stateStaleReason, reason, StringComparison.Ordinal);
            _stateStale = true;
            _stateStaleReason = reason;
        }
        if (changed)
            RaiseChanged();
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private sealed record TargetReset(
        bool Changed,
        long Generation,
        CancellationTokenSource? Cts,
        string? GameId,
        string? InstanceId);
}
