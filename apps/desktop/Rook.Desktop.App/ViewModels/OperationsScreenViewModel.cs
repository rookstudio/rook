using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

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
        FractionText = Presentation.Percent(summary.Fraction);
        Stage = summary.Stage ?? string.Empty;
        StartedAt = Presentation.Timestamp(summary.StartedAt);
        CompletedAt = Presentation.Timestamp(summary.CompletedAt);
        ErrorCode = summary.ErrorCode ?? summary.Error?.Code ?? string.Empty;
        GameId = summary.GameId ?? string.Empty;
        TargetId = summary.TargetId ?? string.Empty;
    }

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

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        Operations = _core.Operations
            .Select(operation => new OperationSummaryViewModel(operation))
            .ToArray();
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
