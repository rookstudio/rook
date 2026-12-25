using System.Collections.ObjectModel;
using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.App.Platform;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One bounded operation log line projected for display.</summary>
public sealed record OperationLogLineViewModel(long Sequence, string Level, string Message);

/// <summary>One informational (non-answerable) operation prompt with optional external link.</summary>
public sealed class InformationalPromptViewModel
{
    /// <summary>Creates an informational prompt projection.</summary>
    public InformationalPromptViewModel(OperationPrompt prompt, ExternalLinkService links)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(links);
        PromptId = prompt.PromptId;
        Label = prompt.Label;
        Lines = prompt.Lines ?? [];
        LinesText = string.Join(Environment.NewLine, Lines);
        Uri = prompt.Kind == PromptKind.OpenUrl ? prompt.DefaultText : null;
        IsOpenUrl = prompt.Kind == PromptKind.OpenUrl;
        CanOpenUrl = IsOpenUrl && ExternalLinkService.IsAllowed(Uri);
        OpenUrlCommand = new AsyncRelayCommand(
            () => links.OpenAsync(Uri),
            () => CanOpenUrl);
    }

    /// <summary>Prompt id.</summary>
    public string PromptId { get; }

    /// <summary>Prompt label.</summary>
    public string Label { get; }

    /// <summary>Informational lines.</summary>
    public IReadOnlyList<string> Lines { get; }

    /// <summary>Lines joined for display.</summary>
    public string LinesText { get; }

    /// <summary>Optional http/https URI.</summary>
    public string? Uri { get; }

    /// <summary>Whether this prompt is an OpenUrl prompt.</summary>
    public bool IsOpenUrl { get; }

    /// <summary>Whether the URI passed the http/https allowlist.</summary>
    public bool CanOpenUrl { get; }

    /// <summary>Opens the allowlisted URI through the platform launcher.</summary>
    public ICommand OpenUrlCommand { get; }
}

/// <summary>One tracked operation session projected for the shell operation dock.</summary>
public sealed class OperationItemViewModel
{
    private readonly OperationViewState _state;
    private readonly CancelResult? _cancel;

    internal bool Matches(OperationSession session) =>
        ReferenceEquals(_state, session.State) && IsFaulted == session.IsFaulted
        && _cancel == session.LastCancelResult && Title == session.Title && Kind == session.Kind
        && GameId == session.GameId && TargetId == session.TargetId && _trackedAt == session.RetainedAt;

    /// <summary>Creates an operation projection with its explicit cancel command.</summary>
    public OperationItemViewModel(
        OperationSession session,
        ExternalLinkService links,
        Func<string, Task> cancelOperation)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(cancelOperation);
        OperationId = session.OperationId;
        Title = session.Title;
        Kind = session.Kind;
        GameId = session.GameId;
        _trackedAt = session.RetainedAt;
        TargetId = session.TargetId;
        _state = session.State;
        _cancel = session.LastCancelResult;
        IsFaulted = session.IsFaulted;
        Finished = _state.Finished;
        IsLive = !Finished && !IsFaulted;
        var status = _state.Status;
        StatusText = status?.ToString()
            ?? (IsFaulted ? "Faulted" : Finished ? "Finished" : "Running");
        StatusTone = Presentation.Tone(
            status is { } value
                ? StatusPresentation.FromOperationStatus(value)
                : IsFaulted
                    ? Rook.Desktop.Core.Errors.StatusTone.Error
                    : Rook.Desktop.Core.Errors.StatusTone.Neutral);
        Fraction = _state.Fraction;
        FractionText = Presentation.Percent(Fraction);
        Stage = _state.Stage ?? string.Empty;
        Logs = _state.Logs
            .Select(log => new OperationLogLineViewModel(log.Sequence, log.Level, log.Message))
            .ToArray();
        Diagnostics = _state.Diagnostics
            .Where(item => !_state.HistoryTruncated || item.Code != Rook.Desktop.Core.Common.DesktopErrorCodes.OperationHistoryTruncated)
            .Select(item => new DiagnosticRowViewModel(ErrorPresenter.PresentDiagnostic(item)))
            .ToArray();
        (ErrorMessage, ErrorText) = _state.Error is { } error
            ? (error.Message, $"{error.Code}: {error.Message}")
            : IsFaulted && session.FaultError is { } fault
                ? (fault.Message, $"{fault.Code}: {fault.Message}")
                : (string.Empty, string.Empty);
        HistoryTruncated = _state.HistoryTruncated;
        PendingPromptsTruncated = _state.PendingPromptsTruncated;
        CancelRequested = IsLive && _cancel is { Accepted: true };
        CanCancel = IsLive && !CancelRequested;
        LastCancelText = _cancel is { } cancel
            ? (cancel.Accepted ? "Cancellation accepted" : $"Cancellation refused: {cancel.Code ?? "unknown"}")
            : string.Empty;
        PendingPromptCount = _state.PendingPrompts.Count;
        InformationalPrompts = _state.InformationalPrompts
            .Select(prompt => new InformationalPromptViewModel(prompt, links))
            .ToArray();
        CancelCommand = new AsyncRelayCommand(
            () => cancelOperation(OperationId),
            () => CanCancel);
    }

    /// <summary>Operation id.</summary>
    public string OperationId { get; }

    /// <summary>Operation title.</summary>
    public string Title { get; }

    /// <summary>Operation kind token.</summary>
    public string Kind { get; }

    public string? GameId { get; }
    public string? TargetId { get; }
    private readonly DateTimeOffset _trackedAt;
    public string TimeLabel => (IsLive ? "Tracking since " : "Finished ") + _trackedAt.ToLocalTime().ToString("g");
    public string ProgressText => CancelRequested ? "Canceling…" : ShowPercent ? FractionText : StatusText;
    public bool NeedsAttention => HasErrorText || IsFaulted || _state.Status == Re.Application.OperationStatus.Failed;

    /// <summary>Lifecycle status text.</summary>
    public string StatusText { get; }

    /// <summary>Semantic tone token.</summary>
    public string StatusTone { get; }

    /// <summary>Progress fraction.</summary>
    public double Fraction { get; }
    public bool Indeterminate => IsLive && Fraction <= 0;
    public bool ShowPercent => IsLive && Fraction > 0;
    public string ErrorMessage { get; }

    /// <summary>Progress percentage text.</summary>
    public string FractionText { get; }

    /// <summary>Current stage.</summary>
    public string Stage { get; }

    /// <summary>Bounded log lines.</summary>
    public IReadOnlyList<OperationLogLineViewModel> Logs { get; }

    /// <summary>Bounded diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Diagnostics { get; }

    /// <summary>Terminal or summary error text.</summary>
    public string ErrorText { get; }

    /// <summary>Whether a terminal event applied.</summary>
    public bool Finished { get; }

    /// <summary>Whether the session still occupies a live watch slot.</summary>
    public bool IsLive { get; }

    /// <summary>Whether the watch faulted.</summary>
    public bool IsFaulted { get; }

    /// <summary>Whether history was trimmed.</summary>
    public bool HistoryTruncated { get; }

    /// <summary>Whether pending prompts were truncated.</summary>
    public bool PendingPromptsTruncated { get; }

    /// <summary>Whether cancellation was accepted and the operation is not finished.</summary>
    public bool CancelRequested { get; }

    /// <summary>Whether an explicit cancel request can be sent.</summary>
    public bool CanCancel { get; }

    /// <summary>Last cancellation result text.</summary>
    public string LastCancelText { get; }

    /// <summary>Number of answerable pending prompts.</summary>
    public int PendingPromptCount { get; }

    /// <summary>Informational prompts shown in the operation detail.</summary>
    public IReadOnlyList<InformationalPromptViewModel> InformationalPrompts { get; }

    /// <summary>Explicit cooperative cancel command.</summary>
    public ICommand CancelCommand { get; }

    /// <summary>Whether any informational prompt exists.</summary>
    public bool HasInformationalPrompts => InformationalPrompts.Count > 0;

    /// <summary>Whether error text exists.</summary>
    public bool HasErrorText => ErrorText.Length > 0;

    /// <summary>Whether diagnostics exist.</summary>
    public bool HasDiagnostics => Diagnostics.Count > 0;

    /// <summary>Whether logs exist.</summary>
    public bool HasLogs => Logs.Count > 0;
}

/// <summary>Stable focus and button identity across progress ticks.</summary>
public sealed class ActivityRow : ObservableObject
{
    private OperationItemViewModel _item;
    private string _scope;

    private LibraryRowViewModel? _game;
    internal ActivityRow(OperationItemViewModel item, string scope, LibraryRowViewModel? game) =>
        (_item, _scope, _game) = (item, scope, game);

    public LibraryRowViewModel? Game
    {
        get => _game;
        internal set => SetProperty(ref _game, value);
    }

    public OperationItemViewModel Item
    {
        get => _item;
        internal set => SetProperty(ref _item, value);
    }

    public string Scope
    {
        get => _scope;
        internal set => SetProperty(ref _scope, value);
    }
}

/// <summary>UI-thread adapter for the shell-level operation dock. It is independent of the active
/// route; all session/prompt notifications reach it through the shell window gate.</summary>
public sealed class OperationDockViewModel : ObservableObject
{
    private readonly OperationBoard _board;
    private readonly ExternalLinkService _links;
    private readonly Func<Exception, Task> _reportError;
    private readonly Action _requestRefresh;
    private IReadOnlyList<OperationItemViewModel> _items = [];

    /// <summary>Creates the operation dock adapter.</summary>
    public OperationDockViewModel(
        OperationBoard board,
        ExternalLinkService links,
        Func<Exception, Task> reportError,
        Action requestRefresh)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        _board = board;
        _links = links;
        _reportError = reportError;
        _requestRefresh = requestRefresh;
        Refresh();
    }

    /// <summary>Tracked operations, recent first.</summary>
    public IReadOnlyList<OperationItemViewModel> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    /// <summary>Whether any tracked operation exists.</summary>
    public bool HasOperations => Items.Count > 0;

    /// <summary>Number of live sessions.</summary>
    public int LiveCount { get; private set; }
    public bool HasLive => LiveCount > 0;
    public ObservableCollection<ActivityRow> Activity { get; } = [];
    public ActivityRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                OnPropertyChanged(nameof(ShowDetails));
        }
    }
    public bool ShowDetails => Selected is not null;
    private ActivityRow? _selected;
    private bool _presenting;

    internal OperationNames Names { get; init; } = new();

    internal bool IsPresenting => _presenting;

    internal void RefreshNames()
    {
        foreach (var row in Activity)
        {
            row.Scope = Names.Scope(row.Item.GameId, row.Item.TargetId);
            row.Game = Names.Lookup(row.Item.GameId);
        }
    }

    internal void Present(bool visible)
    {
        _presenting = visible;
        Selected = null;
        if (visible) UpdateActivity();
        else Activity.Clear();
    }

    private void UpdateActivity()
    {
        // Never clip active work. A task being inspected stays available even if it ages out.
        var index = 0;
        foreach (var item in Items.Where(item => item.IsLive)
                     .Concat(Items.Where(item => !item.IsLive).Take(5)))
        {
            var old = index;
            while (old < Activity.Count && Activity[old].Item.OperationId != item.OperationId) old++;
            var scope = Names.Scope(item.GameId, item.TargetId);
            if (old == Activity.Count)
                Activity.Insert(index, new ActivityRow(item, scope, Names.Lookup(item.GameId)));
            else
            {
                if (old != index) Activity.Move(old, index);
                Activity[index].Item = item;
                Activity[index].Scope = scope;
                Activity[index].Game = Names.Lookup(item.GameId);
            }
            index++;
        }
        while (Activity.Count > index) Activity.RemoveAt(Activity.Count - 1);
        if (Selected is { } selected && !Activity.Contains(selected)
            && Items.FirstOrDefault(item => item.OperationId == selected.Item.OperationId) is { } current)
            selected.Item = current;
    }

    /// <summary>Explicitly requests cooperative cancellation for one operation. Never called on
    /// navigation or disposal.</summary>
    public async Task CancelAsync(string operationId)
    {
        try
        {
            await _board.CancelAsync(operationId).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Copies current Core board state into App projections. Always called on the UI
    /// thread.</summary>
    public void Refresh()
    {
        // Navigation and unrelated operations must not rebuild retained logs or reset the dock.
        var sessions = _board.Sessions;
        OperationItemViewModel[]? next = sessions.Count == Items.Count ? null : new OperationItemViewModel[sessions.Count];
        for (var i = 0; i < sessions.Count; i++)
        {
            if (i < Items.Count && Items[i].Matches(sessions[i]))
            {
                if (next is not null) next[i] = Items[i];
                continue;
            }
            next ??= Items.ToArray();
            next[i] = new OperationItemViewModel(sessions[i], _links, CancelAsync);
        }
        if (next is null) return;
        Items = next;
        LiveCount = next.Count(item => item.IsLive);
        if (_presenting) UpdateActivity();
        OnPropertyChanged(nameof(HasLive));
        OnPropertyChanged(nameof(HasOperations));
        OnPropertyChanged(nameof(LiveCount));
    }
}
