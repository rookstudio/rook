using System.Windows.Input;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Overview;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One overview game card projected for the UI thread.</summary>
public sealed class OverviewGameCardViewModel
{
    /// <summary>Creates a card projection with its Open command.</summary>
    public OverviewGameCardViewModel(GameCard card, Action<string> openGame)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(openGame);
        GameId = card.GameId;
        DisplayName = card.DisplayName;
        Ready = card.Ready;
        Summary = card.Summary ?? string.Empty;
        InstallState = card.InstallState;
        InstallDetail = card.InstallDetail ?? string.Empty;
        InstallTone = Presentation.Tone(StatusPresentation.FromInstallState(card.InstallState));
        ReadyTone = Presentation.Tone(StatusPresentation.FromReady(card.Ready));
        UnavailableText = card.UnavailableReason is { } reason
            ? $"{reason.Code}: {reason.Message}"
            : string.Empty;
        Facts = card.Facts
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new OverviewFactViewModel(pair.Key, pair.Value))
            .ToArray();
        Steps = card.Steps
            .Select(step => new OverviewStepViewModel(step.Label, step.Done))
            .ToArray();
        OpenCommand = new RelayCommand(() => openGame(GameId));
    }

    /// <summary>Stable game id.</summary>
    public string GameId { get; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; }

    /// <summary>Whether the game reported ready.</summary>
    public bool Ready { get; }

    /// <summary>Readiness summary.</summary>
    public string Summary { get; }

    /// <summary>Install state token.</summary>
    public string InstallState { get; }

    /// <summary>Install detail text.</summary>
    public string InstallDetail { get; }

    /// <summary>Semantic install tone token.</summary>
    public string InstallTone { get; }

    /// <summary>Semantic readiness tone token.</summary>
    public string ReadyTone { get; }

    /// <summary>Unavailable diagnostic text, when present.</summary>
    public string UnavailableText { get; }

    /// <summary>Ordered display facts.</summary>
    public IReadOnlyList<OverviewFactViewModel> Facts { get; }

    /// <summary>Readiness steps.</summary>
    public IReadOnlyList<OverviewStepViewModel> Steps { get; }

    /// <summary>Command opening this game's workspace route.</summary>
    public ICommand OpenCommand { get; }

    /// <summary>Whether unavailable text is present.</summary>
    public bool HasUnavailableReason => UnavailableText.Length > 0;
}

/// <summary>One game fact row.</summary>
public sealed record OverviewFactViewModel(string Key, string Value);

/// <summary>One readiness step row.</summary>
public sealed record OverviewStepViewModel(string Label, bool Done);

/// <summary>One account summary row.</summary>
public sealed class OverviewAccountViewModel
{
    /// <summary>Creates an account projection.</summary>
    public OverviewAccountViewModel(AccountSummary account)
    {
        ArgumentNullException.ThrowIfNull(account);
        Id = account.Id;
        Provider = account.Provider;
        Username = account.Username;
        Selected = account.Selected;
        Offline = account.Offline;
        var healthState = account.Health?.State;
        HealthState = healthState ?? string.Empty;
        HealthTone = Presentation.Tone(StatusPresentation.FromAccountHealth(healthState));
        HealthText = string.IsNullOrEmpty(healthState) ? (account.Offline ? "offline" : "unknown") : healthState;
    }

    /// <summary>Account id.</summary>
    public string Id { get; }

    /// <summary>Provider id.</summary>
    public string Provider { get; }

    /// <summary>Account username.</summary>
    public string Username { get; }

    /// <summary>Whether this account is selected.</summary>
    public bool Selected { get; }

    /// <summary>Whether the account is offline-only.</summary>
    public bool Offline { get; }

    /// <summary>Health state token.</summary>
    public string HealthState { get; }

    /// <summary>Health tone token.</summary>
    public string HealthTone { get; }

    /// <summary>Display health text.</summary>
    public string HealthText { get; }
}

/// <summary>UI-thread adapter for the read-only overview surface.</summary>
public sealed class OverviewScreenViewModel : ObservableObject
{
    private readonly OverviewViewModel _core;
    private readonly Action<string> _openGame;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<OverviewGameCardViewModel> _games = [];
    private IReadOnlyList<OverviewAccountViewModel> _accounts = [];
    private IReadOnlyList<DiagnosticRowViewModel> _diagnostics = [];
    private ErrorViewModel? _error;
    private string? _selectedGameId;
    private string? _selectedAccountId;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasDiagnostics;
    private bool _hasAccounts;
    private string _snapshotStamp = string.Empty;

    /// <summary>Creates the overview adapter over the Core overview view model.</summary>
    public OverviewScreenViewModel(
        OverviewViewModel core,
        Action<string> openGame,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(openGame);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _openGame = openGame;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        Refresh();
    }

    /// <summary>Game cards.</summary>
    public IReadOnlyList<OverviewGameCardViewModel> Games
    {
        get => _games;
        private set => SetProperty(ref _games, value);
    }

    /// <summary>Account summaries.</summary>
    public IReadOnlyList<OverviewAccountViewModel> Accounts
    {
        get => _accounts;
        private set => SetProperty(ref _accounts, value);
    }

    /// <summary>Snapshot diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Diagnostics
    {
        get => _diagnostics;
        private set => SetProperty(ref _diagnostics, value);
    }

    /// <summary>Last presented overview error.</summary>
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

    /// <summary>Selected game id.</summary>
    public string? SelectedGameId
    {
        get => _selectedGameId;
        private set => SetProperty(ref _selectedGameId, value);
    }

    /// <summary>Host-selected account id.</summary>
    public string? SelectedAccountId
    {
        get => _selectedAccountId;
        private set => SetProperty(ref _selectedAccountId, value);
    }

    /// <summary>Whether a snapshot has loaded.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether the first load is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether a loaded snapshot is being refreshed.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether the loaded snapshot is empty.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether diagnostics are present.</summary>
    public bool HasDiagnostics
    {
        get => _hasDiagnostics;
        private set => SetProperty(ref _hasDiagnostics, value);
    }

    /// <summary>Whether an accounts section is included.</summary>
    public bool HasAccounts
    {
        get => _hasAccounts;
        private set => SetProperty(ref _hasAccounts, value);
    }

    /// <summary>Snapshot stamp display text.</summary>
    public string SnapshotStamp
    {
        get => _snapshotStamp;
        private set => SetProperty(ref _snapshotStamp, value);
    }

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Requests a fresh overview snapshot.</summary>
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

    /// <summary>Opens a game workspace through the shell navigation callback.</summary>
    public void OpenGame(string gameId) => _openGame(gameId);

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        Games = _core.Games
            .Select(card => new OverviewGameCardViewModel(card, OpenGame))
            .ToArray();
        Accounts = _core.Accounts
            .Select(account => new OverviewAccountViewModel(account))
            .ToArray();
        Diagnostics = _core.Diagnostics
            .Select(item => new DiagnosticRowViewModel(item))
            .ToArray();
        Error = _errorFactory(_core.Error);
        SelectedGameId = _core.SelectedGameId;
        SelectedAccountId = _core.SelectedAccountId;
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsEmpty;
        HasDiagnostics = Diagnostics.Count > 0;
        HasAccounts = _core.IncludesAccounts;
        SnapshotStamp = _core.Stamp is { } stamp
            ? $"{stamp.CatalogGeneration} r{stamp.Revision}"
            : string.Empty;
    }
}
