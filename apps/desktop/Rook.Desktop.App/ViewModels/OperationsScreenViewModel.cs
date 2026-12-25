using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Resolve names once per game and target without navigating or loading other games.</summary>
internal sealed class OperationNames
{
    private readonly Dictionary<(string?, string?), string> _labels = [];
    private readonly Dictionary<string, LibraryRowViewModel?> _games = new(StringComparer.Ordinal);
    internal Func<string, LibraryRowViewModel?>? Game { get; init; }
    internal Func<string, string, string?>? Target { get; init; }

    internal void Clear()
    {
        _labels.Clear();
        _games.Clear();
    }

    internal LibraryRowViewModel? Lookup(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (!_games.TryGetValue(id, out var game)) _games[id] = game = Game?.Invoke(id);
        return game;
    }

    internal string Scope(string? game, string? target)
    {
        if (_labels.TryGetValue((game, target), out var label)) return label;
        var title = Lookup(game)?.DisplayName ?? game;
        var name = target is not null && game is not null ? Target?.Invoke(game, target) ?? target : target;
        return _labels[(game, target)] = string.IsNullOrEmpty(title) ? name ?? ""
            : string.IsNullOrEmpty(name) || name == title ? title : $"{title}  ·  {name}";
    }
}

/// <summary>One retained operation summary row projected for the operations screen.</summary>
public sealed class OperationSummaryViewModel
{
    /// <summary>Creates a summary row.</summary>
    public OperationSummaryViewModel(OperationSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        OperationId = summary.OperationId;
        Title = summary.Title;
        Kind = summary.Kind;
        StatusText = summary.Status.ToString();
        StatusTone = Presentation.Tone(StatusPresentation.FromOperationStatus(summary.Status));
        Fraction = summary.Fraction;
        Running = !OperationEventReducer.IsTerminal(summary.Status);
        FractionText = Presentation.Percent(summary.Fraction);
        Stage = summary.Stage ?? string.Empty;
        StartedAt = Presentation.Timestamp(summary.StartedAt);
        CompletedAt = Presentation.Timestamp(summary.CompletedAt);
        ErrorCode = summary.ErrorCode ?? summary.Error?.Code ?? string.Empty;
        GameId = summary.GameId ?? string.Empty;
        TargetId = summary.TargetId ?? string.Empty;
    }

    public string Scope { get; internal init; } = "";
    public LibraryRowViewModel? Game { get; internal init; }
    public bool HasError => ErrorCode.Length > 0;
    public bool Running { get; }
    public bool Indeterminate => Running && Fraction <= 0;
    public string Details => $"{Kind}  ·  {OperationId}";
    public bool Matches(string query) =>
        Title.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Scope.Contains(query, StringComparison.OrdinalIgnoreCase)
        || GameId.Contains(query, StringComparison.OrdinalIgnoreCase)
        || TargetId.Contains(query, StringComparison.OrdinalIgnoreCase)
        || StatusText.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Stage.Contains(query, StringComparison.OrdinalIgnoreCase)
        || OperationId.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Operation id.</summary>
    public string OperationId { get; }

    /// <summary>Operation title.</summary>
    public string Title { get; }

    /// <summary>Operation kind token.</summary>
    public string Kind { get; }

    /// <summary>Status text.</summary>
    public string StatusText { get; }

    /// <summary>Semantic status tone token.</summary>
    public string StatusTone { get; }

    /// <summary>Progress fraction.</summary>
    public double Fraction { get; }

    /// <summary>Progress percentage text.</summary>
    public string FractionText { get; }

    /// <summary>Current stage.</summary>
    public string Stage { get; }

    /// <summary>Started timestamp text.</summary>
    public string StartedAt { get; }

    /// <summary>Completed timestamp text.</summary>
    public string CompletedAt { get; }

    /// <summary>Error code when present.</summary>
    public string ErrorCode { get; }

    /// <summary>Optional game id.</summary>
    public string GameId { get; }

    /// <summary>Optional target id.</summary>
    public string TargetId { get; }
}

/// <summary>UI-thread adapter for the paged operations list. Live sessions and prompts live on the
/// shell operation dock and dialog.</summary>
public sealed class OperationsScreenViewModel : ObservableObject
{
    private readonly OperationsViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<OperationSummaryViewModel> _operations = [];
    private ErrorViewModel? _error;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasMore;
    private bool _isLoadingMore;
    private string _search = "";
    internal OperationNames Names { get; set; } = new();

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? "")) Filter();
        }
    }

    public IReadOnlyList<OperationSummaryViewModel> Results { get; private set; } = [];
    public bool NoMatches => Operations.Count > 0 && Results.Count == 0;

    private void Filter()
    {
        var query = Search.Trim();
        Results = query.Length == 0 ? Operations : Operations.Where(item => item.Matches(query)).ToArray();
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(NoMatches));
    }

    /// <summary>Creates the operations screen adapter.</summary>
    public OperationsScreenViewModel(
        OperationsViewModel core,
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
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync);
        Refresh();
    }

    /// <summary>Retained operation summaries.</summary>
    public IReadOnlyList<OperationSummaryViewModel> Operations
    {
        get => _operations;
        private set => SetProperty(ref _operations, value);
    }

    /// <summary>Last query or attach error.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Whether an error is present.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether a first page loaded.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether first-page loading is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether refresh is in flight.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether the loaded page is empty.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether more pages exist.</summary>
    public bool HasMore
    {
        get => _hasMore;
        private set => SetProperty(ref _hasMore, value);
    }

    /// <summary>Whether an additional page is loading.</summary>
    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set => SetProperty(ref _isLoadingMore, value);
    }

    /// <summary>Number of live board sessions.</summary>
    public int LiveCount => _core.LiveCount;

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Load more command.</summary>
    public AsyncRelayCommand LoadMoreCommand { get; }

    /// <summary>Refreshes the first page.</summary>
    public async Task RefreshAsync()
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

    /// <summary>Loads the next page.</summary>
    public async Task LoadMoreAsync()
    {
        try
        {
            await _core.LoadMoreAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    private OperationSummaryViewModel Project(OperationSummary summary)
    {
        // A watch may have advanced since the last history page. Never regress a newer summary.
        if (!OperationEventReducer.IsTerminal(summary.Status)
            && _core.Board.GetSession(summary.OperationId) is { } session
            && session.State is { Status: { } status } state && state.LastSequence > summary.LastSequence)
        {
            summary = summary with
            {
                Status = status, Stage = state.Stage, Fraction = state.Fraction, Error = state.Error,
                GameId = session.GameId ?? summary.GameId, TargetId = session.TargetId ?? summary.TargetId,
            };
        }
        return new OperationSummaryViewModel(summary)
        {
            Scope = Names.Scope(summary.GameId, summary.TargetId),
            Game = Names.Lookup(summary.GameId),
        };
    }

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        Operations = _core.Operations.Select(Project).ToArray();
        Filter();
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsEmpty;
        HasMore = _core.HasMore;
        IsLoadingMore = _core.IsLoadingMore;
        OnPropertyChanged(nameof(LiveCount));
    }
}
