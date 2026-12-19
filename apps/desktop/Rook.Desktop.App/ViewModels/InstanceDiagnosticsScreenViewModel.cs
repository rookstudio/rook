using System.Globalization;
using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One declared diagnostic source selector row.</summary>
public sealed class DiagnosticsSourceRowViewModel
{
    /// <summary>Creates a source selection row.</summary>
    public DiagnosticsSourceRowViewModel(
        string id,
        string displayName,
        string kind,
        bool isSelected,
        ICommand selectCommand)
    {
        ArgumentNullException.ThrowIfNull(selectCommand);
        Id = id;
        DisplayName = displayName;
        Kind = kind;
        IsSelected = isSelected;
        SelectCommand = selectCommand;
    }

    /// <summary>Declared source id.</summary>
    public string Id { get; }

    /// <summary>Safe display label.</summary>
    public string DisplayName { get; }

    /// <summary>Closed source kind token.</summary>
    public string Kind { get; }

    /// <summary>Whether this is the currently selected source.</summary>
    public bool IsSelected { get; }

    /// <summary>Selection command.</summary>
    public ICommand SelectCommand { get; }

    /// <summary>Button label.</summary>
    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;

    /// <summary>Muted detail line.</summary>
    public string DetailText => $"{Kind} · {Id}";
}

/// <summary>One bounded evidence line under a finding.</summary>
public sealed record DiagnosticsEvidenceRowViewModel(
    string SourceName,
    string LineText,
    string Excerpt,
    bool HasLine);

/// <summary>One closed host-built diagnostic action. Commands only re-run or switch the declared
/// log source; unknown kinds stay non-executable.</summary>
public sealed class DiagnosticsActionViewModel
{
    /// <summary>Creates an action projection.</summary>
    public DiagnosticsActionViewModel(string kind, string label, ICommand? command)
    {
        Kind = kind;
        Label = label;
        Command = command;
    }

    /// <summary>Closed action kind token.</summary>
    public string Kind { get; }

    /// <summary>Display label.</summary>
    public string Label { get; }

    /// <summary>Typed command when the action applies to this surface.</summary>
    public ICommand? Command { get; }

    /// <summary>Whether the action can be executed here.</summary>
    public bool CanExecute => Command is not null;
}

/// <summary>Expandable finding row projected for the workspace.</summary>
public sealed class DiagnosticsFindingRowViewModel : ObservableObject
{
    private readonly Action<bool> _expandedChanged;
    private bool _isExpanded;
    private ICommand? _toggleExpandedCommand;

    /// <summary>Creates a finding row.</summary>
    public DiagnosticsFindingRowViewModel(
        InstanceDiagnosticFinding finding,
        string sourceNameFallback,
        IReadOnlyList<DiagnosticsEvidenceRowViewModel> evidence,
        IReadOnlyList<DiagnosticsActionViewModel> actions,
        bool isExpanded,
        Action<bool> expandedChanged)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(expandedChanged);
        _expandedChanged = expandedChanged;
        _isExpanded = isExpanded;
        Code = finding.Code;
        Severity = Presentation.SeverityToken(finding.Severity);
        SeverityLabel = finding.Severity switch
        {
            ApiSeverity.Error => "Error",
            ApiSeverity.Warning => "Warning",
            _ => "Info",
        };
        Tone = Presentation.Tone(StatusPresentation.FromSeverity(finding.Severity));
        Title = string.IsNullOrWhiteSpace(finding.Title) ? finding.Code : finding.Title;
        Detail = finding.Detail;
        ConfidenceText = string.Create(
            CultureInfo.InvariantCulture,
            $"{Math.Clamp(finding.Confidence, 0, 1) * 100:0}% confidence");
        TitleKey = finding.TitleKey;
        DetailKey = finding.DetailKey;
        PackId = finding.PackId;
        Evidence = evidence;
        Actions = actions;
        SourceFallback = sourceNameFallback;
    }

    /// <summary>Stable finding code.</summary>
    public string Code { get; }

    /// <summary>Lowercase severity token.</summary>
    public string Severity { get; }

    /// <summary>Display severity label.</summary>
    public string SeverityLabel { get; }

    /// <summary>Semantic tone token.</summary>
    public string Tone { get; }

    /// <summary>Finding title.</summary>
    public string Title { get; }

    /// <summary>Finding detail.</summary>
    public string Detail { get; }

    /// <summary>Formatted confidence.</summary>
    public string ConfidenceText { get; }

    /// <summary>Optional canonical title key.</summary>
    public string? TitleKey { get; }

    /// <summary>Optional canonical detail key.</summary>
    public string? DetailKey { get; }

    /// <summary>Owning rule pack id, when the finding came from a pack.</summary>
    public string? PackId { get; }

    /// <summary>Evidence rows.</summary>
    public IReadOnlyList<DiagnosticsEvidenceRowViewModel> Evidence { get; }

    /// <summary>Typed continuation actions.</summary>
    public IReadOnlyList<DiagnosticsActionViewModel> Actions { get; }

    /// <summary>Fallback source id used when constructing evidence.</summary>
    public string SourceFallback { get; }

    /// <summary>Whether details are expanded.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExpandLabel));
            _expandedChanged(value);
        }
    }

    /// <summary>Toggle button label.</summary>
    public string ExpandLabel => IsExpanded ? "Hide details" : "Details";

    /// <summary>Toggles the expanded details.</summary>
    public ICommand ToggleExpandedCommand =>
        _toggleExpandedCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded);

    /// <summary>Whether evidence is present.</summary>
    public bool HasEvidence => Evidence.Count > 0;

    /// <summary>Whether typed actions are present.</summary>
    public bool HasActions => Actions.Count > 0;

    /// <summary>Whether a pack id is present.</summary>
    public bool HasPackId => !string.IsNullOrWhiteSpace(PackId);

    /// <summary>Whether keys are present.</summary>
    public bool HasKeys => !string.IsNullOrWhiteSpace(TitleKey) || !string.IsNullOrWhiteSpace(DetailKey);
}

/// <summary>One bounded redacted log line row.</summary>
public sealed class DiagnosticsLogLineViewModel
{
    /// <summary>Creates a log line row.</summary>
    public DiagnosticsLogLineViewModel(InstanceLogLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        LineNumber = line.Line;
        LineText = line.Line.ToString(CultureInfo.InvariantCulture);
        Text = line.Text;
        Level = line.Level;
        Tone = line.Level switch
        {
            "error" or "fatal" => "error",
            "warn" => "warning",
            "info" => "positive",
            _ => "neutral",
        };
    }

    /// <summary>Line position in the bounded read.</summary>
    public int LineNumber { get; }

    /// <summary>Formatted line number.</summary>
    public string LineText { get; }

    /// <summary>Redacted line text.</summary>
    public string Text { get; }

    /// <summary>Lowercase level token.</summary>
    public string Level { get; }

    /// <summary>Semantic tone token.</summary>
    public string Tone { get; }
}

/// <summary>One bounded warning/notice line.</summary>
public sealed record DiagnosticsNoticeViewModel(string Text);

/// <summary>UI-thread adapter for the read-only instance diagnostics and bounded log surface.
/// All decisions come from the typed API through the Core view model; commands never assemble
/// command lines, grant consent, upload data or reach external links.</summary>
public sealed class InstanceDiagnosticsScreenViewModel : ObservableObject
{
    private readonly InstanceDiagnosticsViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private readonly HashSet<string> _expandedFindings = new(StringComparer.Ordinal);
    private IReadOnlyList<DiagnosticsSourceRowViewModel> _sources = [];
    private IReadOnlyList<DiagnosticsFindingRowViewModel> _findings = [];
    private IReadOnlyList<DiagnosticsFindingRowViewModel> _errorFindings = [];
    private IReadOnlyList<DiagnosticsFindingRowViewModel> _warningFindings = [];
    private IReadOnlyList<DiagnosticsFindingRowViewModel> _infoFindings = [];
    private IReadOnlyList<DiagnosticsNoticeViewModel> _warnings = [];
    private IReadOnlyList<DiagnosticsNoticeViewModel> _logWarnings = [];
    private IReadOnlyList<DiagnosticsLogLineViewModel> _logLines = [];
    private ErrorViewModel? _error;
    private ErrorViewModel? _logError;
    private bool _hasTarget;
    private bool _isLoading;
    private bool _isLoadingLog;
    private bool _hasLoaded;
    private bool _hasLoadedLog;
    private bool _fromLastRun;
    private bool _isStale;
    private bool _truncated;
    private bool _logTruncated;
    private bool _isLogWindowed;
    private bool _capabilityUnavailable;
    private bool _hasReport;
    private bool _hasError;
    private bool _hasLogError;
    private bool _hasFindings;
    private bool _hasErrorFindings;
    private bool _hasWarningFindings;
    private bool _hasInfoFindings;
    private bool _hasWarnings;
    private bool _hasLogWarnings;
    private bool _hasLogLines;
    private bool _hasSources;
    private int _findingsCount;
    private int _sourceCount;
    private string _stateMessage = string.Empty;
    private string _runBadgeText = string.Empty;
    private string _staleText = string.Empty;
    private string _sessionSummary = string.Empty;
    private string _selectedSourceText = string.Empty;
    private string _logStateMessage = string.Empty;
    private string _logWindowNotice = string.Empty;
    private string _logSummary = string.Empty;
    private bool _hasStateMessage;
    private bool _hasSessionSummary;
    private bool _hasLogStateMessage;
    private bool _hasLogWindowNotice;
    private bool _hasSelectedSource;
    private bool _canRefresh;
    private bool _canReadLog;

    /// <summary>Creates the diagnostics adapter over the Core diagnostics view model.</summary>
    public InstanceDiagnosticsScreenViewModel(
        InstanceDiagnosticsViewModel core,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RunDiagnosticsCommand = new AsyncRelayCommand(RunDiagnosticsAsync, () => _core.CanRefresh);
        ReadLogCommand = new AsyncRelayCommand(ReadLogAsync, () => _core.CanReadLog);
    }

    /// <summary>Declared source selector rows.</summary>
    public IReadOnlyList<DiagnosticsSourceRowViewModel> Sources
    {
        get => _sources;
        private set => SetProperty(ref _sources, value);
    }

    /// <summary>All findings ordered error, warning then information.</summary>
    public IReadOnlyList<DiagnosticsFindingRowViewModel> Findings
    {
        get => _findings;
        private set => SetProperty(ref _findings, value);
    }

    /// <summary>Error-severity findings.</summary>
    public IReadOnlyList<DiagnosticsFindingRowViewModel> ErrorFindings
    {
        get => _errorFindings;
        private set => SetProperty(ref _errorFindings, value);
    }

    /// <summary>Warning-severity findings.</summary>
    public IReadOnlyList<DiagnosticsFindingRowViewModel> WarningFindings
    {
        get => _warningFindings;
        private set => SetProperty(ref _warningFindings, value);
    }

    /// <summary>Informational findings.</summary>
    public IReadOnlyList<DiagnosticsFindingRowViewModel> InfoFindings
    {
        get => _infoFindings;
        private set => SetProperty(ref _infoFindings, value);
    }

    /// <summary>Report warnings.</summary>
    public IReadOnlyList<DiagnosticsNoticeViewModel> Warnings
    {
        get => _warnings;
        private set => SetProperty(ref _warnings, value);
    }

    /// <summary>Log warnings.</summary>
    public IReadOnlyList<DiagnosticsNoticeViewModel> LogWarnings
    {
        get => _logWarnings;
        private set => SetProperty(ref _logWarnings, value);
    }

    /// <summary>Bounded log lines.</summary>
    public IReadOnlyList<DiagnosticsLogLineViewModel> LogLines
    {
        get => _logLines;
        private set => SetProperty(ref _logLines, value);
    }

    /// <summary>Report or last-run read error.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    /// <summary>Log read error.</summary>
    public ErrorViewModel? LogError
    {
        get => _logError;
        private set => SetProperty(ref _logError, value);
    }

    /// <summary>Whether a game and instance are selected.</summary>
    public bool HasTarget
    {
        get => _hasTarget;
        private set => SetProperty(ref _hasTarget, value);
    }

    /// <summary>Whether a report read is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether a log read is in flight.</summary>
    public bool IsLoadingLog
    {
        get => _isLoadingLog;
        private set => SetProperty(ref _isLoadingLog, value);
    }

    /// <summary>Whether a report request completed.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether a log request completed.</summary>
    public bool HasLoadedLog
    {
        get => _hasLoadedLog;
        private set => SetProperty(ref _hasLoadedLog, value);
    }

    /// <summary>Whether the report came from the last-session snapshot.</summary>
    public bool FromLastRun
    {
        get => _fromLastRun;
        private set => SetProperty(ref _fromLastRun, value);
    }

    /// <summary>Whether the report is stale.</summary>
    public bool IsStale
    {
        get => _isStale;
        private set => SetProperty(ref _isStale, value);
    }

    /// <summary>Whether the report is truncated.</summary>
    public bool Truncated
    {
        get => _truncated;
        private set => SetProperty(ref _truncated, value);
    }

    /// <summary>Whether the log tail is truncated.</summary>
    public bool LogTruncated
    {
        get => _logTruncated;
        private set => SetProperty(ref _logTruncated, value);
    }

    /// <summary>Whether the log tail is windowed.</summary>
    public bool IsLogWindowed
    {
        get => _isLogWindowed;
        private set => SetProperty(ref _isLogWindowed, value);
    }

    /// <summary>Whether diagnostics is unavailable.</summary>
    public bool CapabilityUnavailable
    {
        get => _capabilityUnavailable;
        private set => SetProperty(ref _capabilityUnavailable, value);
    }

    /// <summary>Whether a report is currently presented.</summary>
    public bool HasReport
    {
        get => _hasReport;
        private set => SetProperty(ref _hasReport, value);
    }

    /// <summary>Whether a report error is presented.</summary>
    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    /// <summary>Whether a log error is presented.</summary>
    public bool HasLogError
    {
        get => _hasLogError;
        private set => SetProperty(ref _hasLogError, value);
    }

    /// <summary>Whether any finding is present.</summary>
    public bool HasFindings
    {
        get => _hasFindings;
        private set => SetProperty(ref _hasFindings, value);
    }

    /// <summary>Whether error findings are present.</summary>
    public bool HasErrorFindings
    {
        get => _hasErrorFindings;
        private set => SetProperty(ref _hasErrorFindings, value);
    }

    /// <summary>Whether warning findings are present.</summary>
    public bool HasWarningFindings
    {
        get => _hasWarningFindings;
        private set => SetProperty(ref _hasWarningFindings, value);
    }

    /// <summary>Whether informational findings are present.</summary>
    public bool HasInfoFindings
    {
        get => _hasInfoFindings;
        private set => SetProperty(ref _hasInfoFindings, value);
    }

    /// <summary>Whether report warnings are present.</summary>
    public bool HasWarnings
    {
        get => _hasWarnings;
        private set => SetProperty(ref _hasWarnings, value);
    }

    /// <summary>Whether log warnings are present.</summary>
    public bool HasLogWarnings
    {
        get => _hasLogWarnings;
        private set => SetProperty(ref _hasLogWarnings, value);
    }

    /// <summary>Whether log lines are present.</summary>
    public bool HasLogLines
    {
        get => _hasLogLines;
        private set => SetProperty(ref _hasLogLines, value);
    }

    /// <summary>Whether declared sources are present.</summary>
    public bool HasSources
    {
        get => _hasSources;
        private set => SetProperty(ref _hasSources, value);
    }

    /// <summary>Whether on-demand diagnostics can be run now.</summary>
    public bool CanRefresh
    {
        get => _canRefresh;
        private set => SetProperty(ref _canRefresh, value);
    }

    /// <summary>Whether the selected source log can be read now.</summary>
    public bool CanReadLog
    {
        get => _canReadLog;
        private set => SetProperty(ref _canReadLog, value);
    }

    /// <summary>Total finding count.</summary>
    public int FindingsCount
    {
        get => _findingsCount;
        private set => SetProperty(ref _findingsCount, value);
    }

    /// <summary>Declared source count.</summary>
    public int SourceCount
    {
        get => _sourceCount;
        private set => SetProperty(ref _sourceCount, value);
    }

    /// <summary>Empty/loading/unavailable state text.</summary>
    public string StateMessage
    {
        get => _stateMessage;
        private set
        {
            if (SetProperty(ref _stateMessage, value))
                HasStateMessage = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>Whether <see cref="StateMessage"/> is non-empty.</summary>
    public bool HasStateMessage
    {
        get => _hasStateMessage;
        private set => SetProperty(ref _hasStateMessage, value);
    }

    /// <summary>Last-run/current-run badge text.</summary>
    public string RunBadgeText
    {
        get => _runBadgeText;
        private set => SetProperty(ref _runBadgeText, value);
    }

    /// <summary>Stale badge text.</summary>
    public string StaleText
    {
        get => _staleText;
        private set => SetProperty(ref _staleText, value);
    }

    /// <summary>Session/exit summary for a last-run snapshot.</summary>
    public string SessionSummary
    {
        get => _sessionSummary;
        private set
        {
            if (SetProperty(ref _sessionSummary, value))
                HasSessionSummary = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>Whether a session summary is present.</summary>
    public bool HasSessionSummary
    {
        get => _hasSessionSummary;
        private set => SetProperty(ref _hasSessionSummary, value);
    }

    /// <summary>Selected source summary.</summary>
    public string SelectedSourceText
    {
        get => _selectedSourceText;
        private set
        {
            if (SetProperty(ref _selectedSourceText, value))
                HasSelectedSource = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>Whether a selected source summary is present.</summary>
    public bool HasSelectedSource
    {
        get => _hasSelectedSource;
        private set => SetProperty(ref _hasSelectedSource, value);
    }

    /// <summary>Empty/loading state text for the log view.</summary>
    public string LogStateMessage
    {
        get => _logStateMessage;
        private set
        {
            if (SetProperty(ref _logStateMessage, value))
                HasLogStateMessage = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>Whether a log state message is present.</summary>
    public bool HasLogStateMessage
    {
        get => _hasLogStateMessage;
        private set => SetProperty(ref _hasLogStateMessage, value);
    }

    /// <summary>Window/truncation notice for the log tail.</summary>
    public string LogWindowNotice
    {
        get => _logWindowNotice;
        private set
        {
            if (SetProperty(ref _logWindowNotice, value))
                HasLogWindowNotice = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>Whether a log window notice is present.</summary>
    public bool HasLogWindowNotice
    {
        get => _hasLogWindowNotice;
        private set => SetProperty(ref _hasLogWindowNotice, value);
    }

    /// <summary>Log summary text.</summary>
    public string LogSummary
    {
        get => _logSummary;
        private set => SetProperty(ref _logSummary, value);
    }

    /// <summary>Runs on-demand diagnostics.</summary>
    public AsyncRelayCommand RunDiagnosticsCommand { get; }

    /// <summary>Reads the selected declared source log.</summary>
    public AsyncRelayCommand ReadLogCommand { get; }

    /// <summary>Runs on-demand diagnostics and refreshes the projection.</summary>
    public async Task RunDiagnosticsAsync()
    {
        try
        {
            await _core.RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Reads the selected declared source log and refreshes the projection.</summary>
    public async Task ReadLogAsync()
    {
        try
        {
            await _core.ReadSelectedLogAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Copies Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        var report = _core.Report;
        var log = _core.Log;
        var sourceNames = (report?.Sources ?? [])
            .GroupBy(source => source.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => string.IsNullOrWhiteSpace(group.First().DisplayName)
                    ? group.First().Id
                    : group.First().DisplayName,
                StringComparer.Ordinal);

        Sources = (_core.Sources)
            .Select(source => new DiagnosticsSourceRowViewModel(
                source.Id,
                source.DisplayName,
                source.Kind,
                string.Equals(source.Id, _core.SelectedSourceId, StringComparison.Ordinal),
                new RelayCommand(() =>
                {
                    _core.SelectSource(source.Id);
                    _requestRefresh();
                })))
            .ToArray();
        var errorFindings = BuildFindings(report, _core.Errors, sourceNames);
        var warningFindings = BuildFindings(report, _core.WarningFindings, sourceNames);
        var infoFindings = BuildFindings(report, _core.Info, sourceNames);
        ErrorFindings = errorFindings;
        WarningFindings = warningFindings;
        InfoFindings = infoFindings;
        Findings = [.. errorFindings, .. warningFindings, .. infoFindings];
        FindingsCount = errorFindings.Count + warningFindings.Count + infoFindings.Count;
        CanRefresh = _core.CanRefresh;
        CanReadLog = _core.CanReadLog;
        HasFindings = FindingsCount > 0;
        HasErrorFindings = errorFindings.Count > 0;
        HasWarningFindings = warningFindings.Count > 0;
        HasInfoFindings = infoFindings.Count > 0;
        SourceCount = Sources.Count;
        HasSources = Sources.Count > 0;
        Warnings = _core.Warnings.Select(text => new DiagnosticsNoticeViewModel(text)).ToArray();
        HasWarnings = Warnings.Count > 0;
        LogWarnings = _core.LogWarnings
            .Select(text => new DiagnosticsNoticeViewModel(text))
            .ToArray();
        HasLogWarnings = LogWarnings.Count > 0;
        LogLines = log?.Lines.Select(line => new DiagnosticsLogLineViewModel(line)).ToArray()
            ?? [];
        HasLogLines = LogLines.Count > 0;

        HasTarget = _core.HasTarget;
        IsLoading = _core.IsLoading;
        IsLoadingLog = _core.IsLoadingLog;
        HasLoaded = _core.HasLoaded;
        HasLoadedLog = _core.HasLoadedLog;
        FromLastRun = _core.FromLastRun;
        IsStale = _core.IsStale;
        Truncated = _core.Truncated;
        LogTruncated = _core.LogTruncated;
        IsLogWindowed = log?.Windowed ?? false;
        CapabilityUnavailable = _core.CapabilityUnavailable;
        HasReport = report is not null;
        Error = _errorFactory(_core.ReportError);
        LogError = _errorFactory(_core.LogError);
        HasError = Error is not null;
        HasLogError = LogError is not null;

        RunBadgeText = report is null
            ? string.Empty
            : _core.FromLastRun
                ? (_core.IsStale ? "last run · stale" : "last run")
                : "current run";
        StaleText = !_core.IsStale
            ? string.Empty
            : _core.StaleReason switch
            {
                "rules.changed" => "Rules changed since this snapshot",
                "state.changed" => "State changed since this read",
                _ => "Report is stale; run diagnostics again",
            };
        SessionSummary = BuildSessionSummary(_core.SessionId, _core.ExitCode);
        var selected = _core.SelectedSource;
        SelectedSourceText = selected is null
            ? string.Empty
            : $"Selected: {(string.IsNullOrWhiteSpace(selected.DisplayName) ? selected.Id : selected.DisplayName)} · {selected.Kind}";
        LogSummary = log is null
            ? string.Empty
            : $"{log.Lines.Count} line(s) · {log.TotalLines} matching line(s)";
        LogWindowNotice = log is null
            ? string.Empty
            : log.Windowed
                ? $"Bounded window: showing {log.Lines.Count} of {log.TotalLines} matching line(s) from line {log.StartLine + 1}."
                : log.Truncated
                    ? "Log tail was truncated by host bounds."
                    : string.Empty;
        LogStateMessage = BuildLogStateMessage();
        StateMessage = BuildStateMessage();

        OnAllPropertiesChanged();
        RunDiagnosticsCommand.RaiseCanExecuteChanged();
        ReadLogCommand.RaiseCanExecuteChanged();
    }

    private IReadOnlyList<DiagnosticsFindingRowViewModel> BuildFindings(
        InstanceDiagnosticsReport? report,
        IReadOnlyList<InstanceDiagnosticFinding> findings,
        IReadOnlyDictionary<string, string> sourceNames)
    {
        if (findings.Count == 0)
            return [];
        var result = new List<DiagnosticsFindingRowViewModel>(findings.Count);
        foreach (var finding in findings)
        {
            var evidence = (finding.Evidence ?? [])
                .Select(item => new DiagnosticsEvidenceRowViewModel(
                    sourceNames.TryGetValue(item.SourceId, out var name)
                        ? name
                        : item.SourceId,
                    item.Line is { } line
                        ? line.ToString(CultureInfo.InvariantCulture)
                        : string.Empty,
                    item.Excerpt,
                    item.Line is not null))
                .ToArray();
            var actions = new List<DiagnosticsActionViewModel>();
            if (finding.Actions is not null)
            {
                foreach (var action in finding.Actions)
                {
                    actions.Add(MapAction(action, report));
                }
            }
            var code = finding.Code;
            result.Add(new DiagnosticsFindingRowViewModel(
                finding,
                code,
                evidence,
                actions,
                _expandedFindings.Contains(code),
                expanded =>
                {
                    if (expanded)
                        _expandedFindings.Add(code);
                    else
                        _expandedFindings.Remove(code);
                }));
        }
        return result;
    }

    private DiagnosticsActionViewModel MapAction(
        NextAction action,
        InstanceDiagnosticsReport? report)
    {
        switch (action.Kind)
        {
            case "rerun-diagnostics":
                return new DiagnosticsActionViewModel(action.Kind, "Run again", RunDiagnosticsCommand);
            case "view-source":
                {
                    var source = report?.Sources.FirstOrDefault(item =>
                            string.Equals(item.Kind, action.Subject, StringComparison.OrdinalIgnoreCase))
                        ?? (action.Subject is null ? _core.SelectedSource : null);
                    ICommand? command = source is null
                        ? null
                        : new RelayCommand(() =>
                        {
                            _core.SelectSource(source.Id);
                            _ = ReadLogAsync();
                        });
                    return new DiagnosticsActionViewModel(action.Kind, "View source log", command);
                }
            case "open-instance":
                return new DiagnosticsActionViewModel(action.Kind, "Open instance", null);
            case "inspect-java":
                return new DiagnosticsActionViewModel(action.Kind, "Inspect Java", null);
            case "inspect-content":
                return new DiagnosticsActionViewModel(action.Kind, "Inspect content", null);
            case "inspect-saves":
                return new DiagnosticsActionViewModel(action.Kind, "Inspect saves", null);
            case "inspect-verify":
                return new DiagnosticsActionViewModel(action.Kind, "Verify install", null);
            default:
                return new DiagnosticsActionViewModel(action.Kind, action.Kind, null);
        }
    }

    private string BuildStateMessage()
    {
        if (!_core.HasTarget)
            return "Select a game instance to inspect diagnostics.";
        if (_core.CapabilityUnavailable)
            return "Diagnostics are unavailable on this host or game.";
        if (_core.ReportError is not null)
            return string.Empty;
        if (!_core.HasLoaded && !_core.IsLoading)
            return "No last-run diagnostics snapshot yet. Run diagnostics to inspect this instance.";
        if (_core.Report is null)
        {
            return _core.HasLoaded && !_core.IsLoading
                ? "No last-run diagnostics snapshot yet. Run diagnostics to inspect this instance."
                : string.Empty;
        }
        if (_core.HasLoaded && !_core.IsLoading && _core.Findings.Count == 0)
        {
            var count = _core.Sources.Count;
            var sources = count == 1 ? "1 source" : $"{count} sources";
            var run = _core.FromLastRun ? "last" : "current";
            return $"No findings from the {run} read; {sources} checked.";
        }
        return string.Empty;
    }

    private string BuildLogStateMessage()
    {
        if (!_core.HasTarget || _core.CapabilityUnavailable)
            return string.Empty;
        if (_core.LogError is not null || _core.IsLoadingLog)
            return string.Empty;
        if (_core.Report is null)
            return string.Empty;
        if (_core.SelectedSourceId is null)
            return "No declared diagnostic source is available for log reading.";
        if (!_core.HasLoadedLog)
            return "Select a declared source and read its bounded tail.";
        if (_core.LogLines.Count == 0)
            return "No log lines matched the bounded tail window.";
        return string.Empty;
    }

    private static string BuildSessionSummary(string? sessionId, int? exitCode)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(sessionId))
            parts.Add($"Session {sessionId}");
        if (exitCode is { } code)
            parts.Add($"Exit {code.ToString(CultureInfo.InvariantCulture)}");
        return string.Join(" · ", parts);
    }
}
