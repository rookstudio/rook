using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Overview;

/// <summary>Toolkit-neutral read-only home surface over the typed overview snapshot. It keeps the
/// last committed snapshot, exposes its cards, accounts, health and diagnostics, selects a game
/// for navigation, and refreshes through the stamp-aware cache after catalog, resync, domain or
/// daemon epoch invalidation.</summary>
public sealed class OverviewViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyList<string> OverviewDomains =
    [
        "games",
        "accounts",
        "targets",
        "checkpoints",
        "content",
        "content-updates",
        "settings",
        "identity",
        "modules",
    ];

    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly NavigationCoordinator? _navigation;
    private readonly QueryCache? _cache;
    private readonly OverviewQuery _query;
    private readonly QueryDescriptor _descriptor;
    private readonly object _gate = new();
    private OverviewSnapshot? _snapshot;
    private StateStamp? _stamp;
    private IReadOnlyList<ApiDiagnostic> _apiDiagnostics = [];
    private IReadOnlyList<DiagnosticItem> _diagnostics = [];
    private PresentedError? _error;
    private string? _selectedGameId;
    private long _generation;
    private long _lastResetVersion;
    private CancellationTokenSource? _loadCts;
    private TaskCompletionSource? _loadCompletion;
    private Task _activeLoad = Task.CompletedTask;
    private bool _isLoading;
    private bool _hasLoaded;
    private bool _disposed;

    /// <summary>Creates the overview surface over the shared application API. When a state
    /// coordinator is supplied, reads are cached and bound to its stamp and resets trigger an
    /// automatic reload once the surface has been loaded.</summary>
    public OverviewViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null,
        NavigationCoordinator? navigation = null,
        OverviewQuery? query = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _state = state;
        _navigation = navigation;
        _query = query ?? new OverviewQuery(true, true);
        _descriptor = new QueryDescriptor(
            new QueryKey(
                "overview",
                $"accounts={_query.IncludeAccounts};stats={_query.IncludeStats}"),
            OverviewDomains);
        _lastResetVersion = state?.ResetVersion ?? -1;
        if (state is not null)
        {
            _cache = new QueryCache(state);
            state.DomainInvalidated += OnDomainInvalidated;
            state.CatalogChanged += OnCatalogChanged;
            state.ResyncRequired += OnResyncRequired;
            state.StampChanged += OnStampChanged;
        }
    }

    /// <summary>Raised after any observable overview surface state changes.</summary>
    public event Action? Changed;

    /// <summary>Last committed host snapshot, or null before first load or after invalidation.</summary>
    public OverviewSnapshot? Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>Cards from the committed snapshot in host order.</summary>
    public IReadOnlyList<GameCard> Games
    {
        get { lock (_gate) return _snapshot?.Games ?? []; }
    }

    /// <summary>Non-secret accounts from the committed snapshot; empty when accounts were not
    /// included or before load.</summary>
    public IReadOnlyList<AccountSummary> Accounts
    {
        get { lock (_gate) return _snapshot?.Accounts ?? []; }
    }

    /// <summary>Whether the committed snapshot included an account section.</summary>
    public bool IncludesAccounts
    {
        get { lock (_gate) return _snapshot?.Accounts is not null; }
    }

    /// <summary>Host-selected account id from the committed snapshot.</summary>
    public string? SelectedAccountId
    {
        get { lock (_gate) return _snapshot?.SelectedAccountId; }
    }

    /// <summary>The selected account summary, when it exists in the committed snapshot.</summary>
    public AccountSummary? SelectedAccount
    {
        get
        {
            lock (_gate)
            {
                if (_snapshot?.Accounts is not { } accounts || _snapshot.SelectedAccountId is not { } id)
                    return null;
                return accounts.FirstOrDefault(account =>
                    string.Equals(account.Id, id, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Selected game id, preserved across refreshes while the game still exists.</summary>
    public string? SelectedGameId
    {
        get { lock (_gate) return _selectedGameId; }
    }

    /// <summary>The selected game's card, when the selection exists in the committed snapshot.</summary>
    public GameCard? SelectedGame
    {
        get
        {
            lock (_gate)
            {
                if (_snapshot is null || _selectedGameId is null)
                    return null;
                return _snapshot.Games.FirstOrDefault(game =>
                    string.Equals(game.GameId, _selectedGameId, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Typed diagnostics returned with the committed snapshot.</summary>
    public IReadOnlyList<ApiDiagnostic> ApiDiagnostics
    {
        get { lock (_gate) return _apiDiagnostics; }
    }

    /// <summary>Diagnostics mapped to redacted presentation items for the overview surface.</summary>
    public IReadOnlyList<DiagnosticItem> Diagnostics
    {
        get { lock (_gate) return _diagnostics; }
    }

    /// <summary>Whether the committed snapshot carries any diagnostic item.</summary>
    public bool HasDiagnostics
    {
        get { lock (_gate) return _diagnostics.Count > 0; }
    }

    /// <summary>Last presented load or refresh refusal, cleared by a new load.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Whether the first snapshot has been committed for the current stamp.</summary>
    public bool HasLoaded
    {
        get { lock (_gate) return _hasLoaded; }
    }

    /// <summary>Whether an overview request is currently in flight.</summary>
    public bool IsLoading
    {
        get { lock (_gate) return _isLoading; }
    }

    /// <summary>Whether a committed snapshot is being refreshed in place.</summary>
    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
                return _hasLoaded && _isLoading;
        }
    }

    /// <summary>Whether a committed snapshot has no games and no load error.</summary>
    public bool IsEmpty
    {
        get
        {
            lock (_gate)
                return _hasLoaded
                    && _snapshot is { Games.Count: 0 }
                    && _error is null
                    && !_isLoading;
        }
    }

    /// <summary>Stamp of the committed snapshot, or null before load or during invalidation.</summary>
    public StateStamp? Stamp
    {
        get { lock (_gate) return _stamp; }
    }

    /// <summary>Catalog generation of the committed snapshot.</summary>
    public string? CatalogGeneration => Stamp?.CatalogGeneration;

    /// <summary>State revision of the committed snapshot.</summary>
    public long? StateRevision => Stamp?.Revision;

    /// <summary>Daemon boot epoch of the committed snapshot.</summary>
    public string? DaemonEpoch => Stamp?.DaemonEpoch;

    /// <summary>Time the committed snapshot was observed by the host.</summary>
    public DateTimeOffset? ObservedAt
    {
        get { lock (_gate) return _snapshot?.ObservedAt; }
    }

    /// <summary>Loads the overview once. Returns immediately when a snapshot is already loaded;
    /// concurrent callers join the active load. A previous error is retried.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad? pending = null;
        Task loadTask;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hasLoaded)
                return;
            if (_loadCompletion is { Task.IsCompleted: false })
            {
                loadTask = _activeLoad;
            }
            else
            {
                pending = PrepareLoadLocked(force: false, ct);
                loadTask = pending.Value.Completion.Task;
            }
        }
        if (pending is { } started)
            Launch(started);
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forces a fresh host read, replacing any in-flight load. A failed refresh keeps the
    /// last committed snapshot and exposes the new error while the old stamp remains valid.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            pending = PrepareLoadLocked(force: true, ct);
        }
        Launch(pending);
        await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Selects one game card without navigating. Unknown ids are allowed so a restored
    /// route can be selected before the snapshot arrives.</summary>
    public void SelectGame(string? gameId)
    {
        if (gameId is not null && string.IsNullOrWhiteSpace(gameId))
            throw new ArgumentException("A selected game id must not be empty.", nameof(gameId));
        bool changed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = !string.Equals(_selectedGameId, gameId, StringComparison.Ordinal);
            if (changed)
                _selectedGameId = gameId;
        }
        if (changed)
            RaiseChanged();
    }

    /// <summary>Selects a game and navigates to its workspace route when navigation is wired.</summary>
    public void OpenGame(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        SelectGame(gameId);
        _navigation?.Navigate(new GameRoute(gameId));
    }

    /// <summary>Opens the currently selected game, if one is selected.</summary>
    public void OpenSelectedGame()
    {
        string? gameId;
        lock (_gate) gameId = _selectedGameId;
        if (gameId is not null)
            OpenGame(gameId);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        TaskCompletionSource? completion;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _generation++;
            cts = _loadCts;
            completion = _loadCompletion;
            _loadCts = null;
            _loadCompletion = null;
            _activeLoad = Task.CompletedTask;
            _isLoading = false;
            _hasLoaded = false;
            _snapshot = null;
            _stamp = null;
            _apiDiagnostics = [];
            _diagnostics = [];
            _error = null;
        }
        CancelCts(cts);
        completion?.TrySetCanceled();
        if (_state is not null)
        {
            _state.DomainInvalidated -= OnDomainInvalidated;
            _state.CatalogChanged -= OnCatalogChanged;
            _state.ResyncRequired -= OnResyncRequired;
            _state.StampChanged -= OnStampChanged;
        }
        _cache?.Dispose();
    }

    private PendingLoad PrepareLoadLocked(bool force, CancellationToken ct)
    {
        CancelCts(_loadCts);
        _generation++;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loadCts = cts;
        _loadCompletion = completion;
        _activeLoad = completion.Task;
        _isLoading = true;
        _error = null;
        if (force)
            _cache?.Invalidate(_descriptor.Key);
        return new PendingLoad(_generation, cts, completion, force);
    }

    private void Launch(PendingLoad pending)
    {
        RaiseChanged();
        _ = ExecuteLoadAsync(pending);
    }

    private async Task ExecuteLoadAsync(PendingLoad pending)
    {
        var token = pending.Cts.Token;
        var canceled = false;
        Exception? failure = null;
        try
        {
            var snapshot = await LoadSnapshotAsync(pending.Force, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            CommitSnapshot(pending.Generation, snapshot);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var current = CompleteLoad(pending, failure, canceled);
        pending.Cts.Dispose();
        if (canceled)
        {
            if (current)
                pending.Completion.TrySetCanceled(CancellationToken.None);
            else
                pending.Completion.TrySetResult();
        }
        else
        {
            pending.Completion.TrySetResult();
        }
    }

    private bool CompleteLoad(PendingLoad pending, Exception? failure, bool canceled)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && pending.Generation == _generation
                && ReferenceEquals(_loadCompletion, pending.Completion);
            if (current)
            {
                if (failure is not null)
                {
                    if (failure is ApiException api
                        && api.Error.Code is ApiErrorCodes.StaleCursor or ApiErrorCodes.InvalidCursor)
                    {
                        _cache?.Invalidate(_descriptor.Key);
                    }
                    _error = ErrorPresenter.Present(failure);
                    _isLoading = false;
                }
                else if (canceled)
                {
                    _isLoading = false;
                }
                _loadCts = null;
                _loadCompletion = null;
                _activeLoad = Task.CompletedTask;
            }
        }
        if (current && (failure is not null || canceled))
            RaiseChanged();
        return current;
    }

    private async Task<OverviewSnapshot> LoadSnapshotAsync(bool force, CancellationToken token)
    {
        if (_cache is not null)
        {
            if (force)
                _cache.Invalidate(_descriptor.Key);
            return await _cache.GetOrLoadAsync(
                _descriptor,
                async cacheToken =>
                {
                    var snapshot = await _api.GetOverviewAsync(_query, cacheToken).ConfigureAwait(false);
                    ValidateSnapshotStamp(snapshot);
                    return snapshot;
                },
                token).ConfigureAwait(false);
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var snapshot = await _api.GetOverviewAsync(_query, token).ConfigureAwait(false);
                ValidateSnapshotStamp(snapshot);
                return snapshot;
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.StaleCursor
                && attempt < 2)
            {
            }
        }
    }

    private void ValidateSnapshotStamp(OverviewSnapshot snapshot)
    {
        if (_state?.CurrentStamp is not { } current)
            return;
        var stamp = new StateStamp(
            snapshot.CatalogGeneration,
            snapshot.StateRevision,
            snapshot.DaemonEpoch);
        if (!stamp.SameEpoch(current))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.StaleCursor,
                "The overview snapshot belongs to a stale catalog generation or daemon epoch."));
        }
    }

    private void CommitSnapshot(long generation, OverviewSnapshot snapshot)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_disposed || generation != _generation)
                return;
            _snapshot = snapshot;
            _stamp = new StateStamp(
                snapshot.CatalogGeneration,
                snapshot.StateRevision,
                snapshot.DaemonEpoch);
            _apiDiagnostics = snapshot.Diagnostics;
            _diagnostics = snapshot.Diagnostics
                .Select(ErrorPresenter.PresentDiagnostic)
                .ToArray();
            _hasLoaded = true;
            _isLoading = false;
            _error = null;
            _lastResetVersion = _state?.ResetVersion ?? _lastResetVersion;
            if (_selectedGameId is not null
                && !snapshot.Games.Any(game =>
                    string.Equals(game.GameId, _selectedGameId, StringComparison.Ordinal)))
            {
                _selectedGameId = null;
            }
            changed = true;
        }
        if (changed)
            RaiseChanged();
    }

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        if (_descriptor.Matches(change))
            InvalidateFromState(dedupeReset: false);
    }

    private void OnCatalogChanged(CatalogChangedEvent _) => InvalidateFromState(dedupeReset: true);

    private void OnResyncRequired(ResyncRequiredEvent _) => InvalidateFromState(dedupeReset: true);

    private void OnStampChanged(StateStamp stamp)
    {
        bool invalidate;
        bool loaded;
        lock (_gate)
        {
            if (_disposed)
                return;
            invalidate = _stamp is { } loadedStamp && !loadedStamp.SameEpoch(stamp);
            loaded = _hasLoaded;
        }
        if (invalidate)
            InvalidateFromState(dedupeReset: false);
        else if (loaded)
            RaiseChanged();
    }

    private void InvalidateFromState(bool dedupeReset)
    {
        PendingLoad? reload = null;
        bool changed = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (dedupeReset && _state is not null)
            {
                var resetVersion = _state.ResetVersion;
                if (_lastResetVersion == resetVersion)
                    return;
                _lastResetVersion = resetVersion;
            }
            if (_hasLoaded || _snapshot is not null)
            {
                CancelCts(_loadCts);
                _snapshot = null;
                _stamp = null;
                _apiDiagnostics = [];
                _diagnostics = [];
                _hasLoaded = false;
                _isLoading = false;
                _error = null;
                _loadCts = null;
                _loadCompletion = null;
                _activeLoad = Task.CompletedTask;
                changed = true;
                reload = PrepareLoadLocked(force: true, CancellationToken.None);
            }
            else if (_error is not null)
            {
                _error = null;
                changed = true;
            }
        }
        if (changed)
            RaiseChanged();
        if (reload is { } pending)
            Launch(pending);
    }

    private static void CancelCts(CancellationTokenSource? cts)
    {
        if (cts is null)
            return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private readonly record struct PendingLoad(
        long Generation,
        CancellationTokenSource Cts,
        TaskCompletionSource Completion,
        bool Force);
}
