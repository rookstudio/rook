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
        var status = session.Status;
        StatusText = status?.ToString()
            ?? (session.IsFaulted ? "Faulted" : session.Finished ? "Finished" : "Running");
        StatusTone = Presentation.Tone(
            status is { } value
                ? StatusPresentation.FromOperationStatus(value)
                : session.IsFaulted
                    ? Rook.Desktop.Core.Errors.StatusTone.Error
                    : Rook.Desktop.Core.Errors.StatusTone.Neutral);
        Fraction = session.Fraction;
        FractionText = Presentation.Percent(session.Fraction);
        Stage = session.Stage ?? string.Empty;
        Logs = session.Logs
            .Select(log => new OperationLogLineViewModel(log.Sequence, log.Level, log.Message))
            .ToArray();
        Diagnostics = session.Diagnostics
            .Select(item => new DiagnosticRowViewModel(ErrorPresenter.PresentDiagnostic(item)))
            .ToArray();
        ErrorText = session.Error is { } error
            ? $"{error.Code}: {error.Message}"
            : session.IsFaulted && session.FaultError is { } fault
                ? $"{fault.Code}: {fault.Message}"
                : string.Empty;
        Finished = session.Finished;
        IsLive = session.IsLive;
        IsFaulted = session.IsFaulted;
        HistoryTruncated = session.HistoryTruncated;
        PendingPromptsTruncated = session.PendingPromptsTruncated;
        CancelRequested = session.CancelRequested;
        CanCancel = session.IsLive && !session.CancelRequested;
        LastCancelText = session.LastCancelResult is { } cancel
            ? (cancel.Accepted ? "Cancellation accepted" : $"Cancellation refused: {cancel.Code ?? "unknown"}")
            : string.Empty;
        PendingPromptCount = session.PendingPrompts.Count;
        InformationalPrompts = session.InformationalPrompts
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

    /// <summary>Lifecycle status text.</summary>
    public string StatusText { get; }

    /// <summary>Semantic tone token.</summary>
    public string StatusTone { get; }

    /// <summary>Progress fraction.</summary>
    public double Fraction { get; }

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
    public int LiveCount => _board.ActiveSessions.Count;

    /// <summary>Whether the dock is visible.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    private bool _isOpen = true;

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
        Items = _board.Sessions
            .Select(session => new OperationItemViewModel(session, _links, CancelAsync))
            .ToArray();
        OnPropertyChanged(nameof(HasOperations));
        OnPropertyChanged(nameof(LiveCount));
    }
}
