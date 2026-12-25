using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.GameWorkspace;

/// <summary>Toolkit-neutral read-only workspace for one selected game. It reads the game card,
/// paged targets and checkpoints, content profiles, managed update status, deployment state for a
/// selected instance and a read-only launch preview through typed API queries only. It never
/// grants consent, starts operations or mutates the host.</summary>
public sealed class GameWorkspaceViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyList<string> CardDomains =
    [
        "games",
        "accounts",
        "targets",
        "checkpoints",
        "content",
        "settings",
        "identity",
        "modules",
    ];

    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly QueryCache? _cache;
    private readonly int _pageSize;
    private readonly object _gate = new();
    private WorkspaceFeeds? _feeds;
    private string? _gameId;
    private GameCard? _game;
    private StateStamp? _gameStamp;
    private PresentedError? _gameError;
    private bool _isLoadingGame;
    private bool _hasLoadedGame;
    private bool _workspaceLoaded;
    private long _cardGeneration;
    private CancellationTokenSource? _cardCts;
    private string? _selectedTargetId;
    private string? _pendingTargetId;
    private string? _targetContentSyncId;
    private bool _selectedTargetExplicit;
    private string? _selectedInstanceId;
    private ContentDeploymentState? _deployment;
    private PresentedError? _deploymentError;
    private bool _isLoadingDeployment;
    private bool _hasLoadedDeployment;
    private bool _deploymentRequested;
    private bool _deploymentNeedsReload;
    private long _deploymentGeneration;
    private CancellationTokenSource? _deploymentCts;
    private LaunchPlanView? _launchPreview;
    private LaunchCommand? _launchPreviewCommand;
    private LaunchCommand? _launchPreviewDefaultInputs;
    private PresentedError? _previewError;
    private bool _isLoadingPreview;
    private StateStamp? _previewStamp;
    private long _previewResetVersion;
    private long _previewGeneration;
    private CancellationTokenSource? _previewCts;
    private long _lastResetVersion;
    private long _workspaceGeneration;
    private CancellationTokenSource? _workspaceCts;
    private TaskCompletionSource? _workspaceCompletion;
    private TaskCompletionSource? _workspaceSignal;
    private Task _activeWorkspaceLoad = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Creates the game workspace over the typed application API. Supplying a state
    /// coordinator binds cached reads and paged feeds to its stamp, so catalog, resync, epoch and
    /// matching domain events invalidate and refresh the workspace.</summary>
    public GameWorkspaceViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null,
        int pageSize = 50)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (pageSize < 1)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        _api = api;
        _state = state;
        _pageSize = pageSize;
        _lastResetVersion = state?.ResetVersion ?? -1;
        Diagnostics = new InstanceDiagnosticsViewModel(api, state);
        Diagnostics.Changed += OnDiagnosticsChanged;
        if (state is not null)
        {
            _cache = new QueryCache(state);
            state.CatalogChanged += OnCatalogChanged;
            state.ResyncRequired += OnResyncRequired;
            state.DomainInvalidated += OnDomainInvalidated;
            state.StampChanged += OnStampChanged;
        }
    }

    /// <summary>Raised after any observable workspace state changes.</summary>
    public event Action? Changed;

    /// <summary>Read-only instance diagnostics and bounded log surface for the selected target.</summary>
    public InstanceDiagnosticsViewModel Diagnostics { get; }

    /// <summary>Selected game id, or null when no game is selected.</summary>
    public string? GameId
    {
        get { lock (_gate) return _gameId; }
    }

    /// <summary>Whether a game is currently selected.</summary>
    public bool HasSelection => GameId is not null;

    /// <summary>Selected game's typed card, or null before load, after invalidation or on failure.</summary>
    public GameCard? Game
    {
        get { lock (_gate) return _game; }
    }

    /// <summary>Stamp carried by the selected game's card.</summary>
    public StateStamp? GameStamp
    {
        get { lock (_gate) return _gameStamp; }
    }

    /// <summary>Last presented game card load error.</summary>
    public PresentedError? GameError
    {
        get { lock (_gate) return _gameError; }
    }

    /// <summary>Whether the game card request is in flight.</summary>
    public bool IsLoadingGame
    {
        get { lock (_gate) return _isLoadingGame; }
    }

    /// <summary>Whether a game card has been committed for the current selection.</summary>
    public bool HasLoadedGame
    {
        get { lock (_gate) return _hasLoadedGame; }
    }

    /// <summary>Whether the complete workspace has completed one load cycle for the selection.</summary>
    public bool HasLoadedWorkspace
    {
        get { lock (_gate) return _workspaceLoaded; }
    }

    /// <summary>Whether the initial target and content choices still have to be
    /// resolved. Updates and deployment details do not block page navigation.</summary>
    public bool IsPreparingNavigation
    {
        get
        {
            WorkspaceFeeds? feeds;
            lock (_gate)
                feeds = _workspaceCompletion is null || _gameError is not null ? null : _feeds;
            return feeds is not null && (feeds.Targets.Stamp is null && feeds.Targets.Error is null
                || feeds.ContentProfiles.Stamp is null && feeds.ContentProfiles.Error is null);
        }
    }

    /// <summary>Whether any workspace section is currently loading. False when no game is
    /// selected or the workspace has been disposed.</summary>
    public bool IsLoadingWorkspace
    {
        get
        {
            WorkspaceFeeds? feeds;
            bool cardLoading;
            bool deploymentLoading;
            lock (_gate)
            {
                if (_disposed || _feeds is null)
                    return false;
                feeds = _feeds;
                cardLoading = _isLoadingGame;
                deploymentLoading = _isLoadingDeployment;
            }
            return cardLoading
                || deploymentLoading
                || feeds.Targets.IsLoading
                || feeds.Checkpoints.IsLoading
                || feeds.ContentProfiles.IsLoading
                || feeds.ContentUpdates.IsLoading;
        }
    }

    /// <summary>Whether the visible target/checkpoint snapshot is retained while a same-game
    /// refresh or invalidation reload is still pending. Retained entries are display snapshots
    /// only: callers must not start mutations from it until this is false.</summary>
    public bool IsTargetSnapshotStale
    {
        get
        {
            var feeds = CurrentFeeds;
            bool gameStale;
            lock (_gate)
            {
                gameStale = _game is not null && (_isLoadingGame || _gameError is not null);
            }
            return gameStale
                || (feeds?.Targets.IsSnapshotStale ?? false)
                || (feeds?.Checkpoints.IsSnapshotStale ?? false);
        }
    }

    /// <summary>Whether the visible content snapshot (profiles, updates or deployment) is
    /// retained while a same-game refresh or invalidation reload is still pending. Retained
    /// entries are display snapshots only and must not drive mutations until this is false.</summary>
    public bool IsContentSnapshotStale
    {
        get
        {
            var feeds = CurrentFeeds;
            bool gameStale;
            bool deploymentStale;
            lock (_gate)
            {
                gameStale = _game is not null && (_isLoadingGame || _gameError is not null);
                deploymentStale = _deployment is not null
                    && (_isLoadingDeployment || _deploymentNeedsReload || _deploymentError is not null);
            }
            return gameStale
                || deploymentStale
                || (feeds?.ContentProfiles.IsSnapshotStale ?? false)
                || (feeds?.ContentUpdates.IsSnapshotStale ?? false);
        }
    }

    /// <summary>Currently selected target id, preserved across refreshes while the target exists.</summary>
    public string? SelectedTargetId
    {
        get { lock (_gate) return _selectedTargetId; }
    }

    /// <summary>The selected target record, when it exists in the loaded targets.</summary>
    public GameTarget? SelectedTarget
    {
        get
        {
            var feeds = CurrentFeeds;
            string? id;
            lock (_gate) id = _selectedTargetId;
            if (feeds is null || id is null)
                return null;
            return feeds.Targets.Items.FirstOrDefault(target =>
                string.Equals(target.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Paged game targets in page order.</summary>
    public IReadOnlyList<GameTarget> Targets => CurrentFeeds?.Targets.Items ?? [];

    /// <summary>Stamp of the loaded targets page.</summary>
    public StateStamp? TargetsStamp => CurrentFeeds?.Targets.Stamp;

    /// <summary>Cursor for the next targets page, when one exists.</summary>
    public string? TargetsNextCursor => CurrentFeeds?.Targets.NextCursor;

    /// <summary>Whether another targets page can be requested.</summary>
    public bool TargetsHasMore => CurrentFeeds?.Targets.HasMore ?? false;

    /// <summary>Whether the targets first page is loading.</summary>
    public bool IsLoadingTargets => CurrentFeeds?.Targets.IsLoading ?? false;

    /// <summary>Whether an additional targets page is loading.</summary>
    public bool IsLoadingMoreTargets => CurrentFeeds?.Targets.IsLoadingMore ?? false;

    /// <summary>Whether loaded targets are being refreshed in place.</summary>
    public bool IsRefreshingTargets
    {
        get
        {
            var feed = CurrentFeeds?.Targets;
            return feed is not null && feed.Stamp is not null && feed.IsLoading;
        }
    }

    /// <summary>Whether a targets page has been committed for the current stamp.</summary>
    public bool HasLoadedTargets => CurrentFeeds?.Targets.Stamp is not null;

    /// <summary>Whether a loaded targets page is empty without an error.</summary>
    public bool IsTargetsEmpty
    {
        get
        {
            var feed = CurrentFeeds?.Targets;
            return feed is not null
                && feed.Stamp is not null
                && feed.Items.Count == 0
                && feed.Error is null
                && !feed.IsLoading
                && !feed.IsLoadingMore;
        }
    }

    /// <summary>Last presented targets load error.</summary>
    public PresentedError? TargetsError => CurrentFeeds?.Targets.Error;

    /// <summary>Paged target checkpoints in page order.</summary>
    public IReadOnlyList<GameTargetCheckpoint> Checkpoints => CurrentFeeds?.Checkpoints.Items ?? [];

    /// <summary>Stamp of the loaded checkpoints page.</summary>
    public StateStamp? CheckpointsStamp => CurrentFeeds?.Checkpoints.Stamp;

    /// <summary>Cursor for the next checkpoints page, when one exists.</summary>
    public string? CheckpointsNextCursor => CurrentFeeds?.Checkpoints.NextCursor;

    /// <summary>Whether another checkpoints page can be requested.</summary>
    public bool CheckpointsHasMore => CurrentFeeds?.Checkpoints.HasMore ?? false;

    /// <summary>Whether the checkpoints first page is loading.</summary>
    public bool IsLoadingCheckpoints => CurrentFeeds?.Checkpoints.IsLoading ?? false;

    /// <summary>Whether an additional checkpoints page is loading.</summary>
    public bool IsLoadingMoreCheckpoints => CurrentFeeds?.Checkpoints.IsLoadingMore ?? false;

    /// <summary>Whether loaded checkpoints are being refreshed in place.</summary>
    public bool IsRefreshingCheckpoints
    {
        get
        {
            var feed = CurrentFeeds?.Checkpoints;
            return feed is not null && feed.Stamp is not null && feed.IsLoading;
        }
    }

    /// <summary>Whether a checkpoints page has been committed for the current stamp.</summary>
    public bool HasLoadedCheckpoints => CurrentFeeds?.Checkpoints.Stamp is not null;

    /// <summary>Whether a loaded checkpoints page is empty without an error.</summary>
    public bool IsCheckpointsEmpty
    {
        get
        {
            var feed = CurrentFeeds?.Checkpoints;
            return feed is not null
                && feed.Stamp is not null
                && feed.Items.Count == 0
                && feed.Error is null
                && !feed.IsLoading
                && !feed.IsLoadingMore;
        }
    }

    /// <summary>Last presented checkpoints load error.</summary>
    public PresentedError? CheckpointsError => CurrentFeeds?.Checkpoints.Error;

    /// <summary>Paged content profiles in page order.</summary>
    public IReadOnlyList<ContentProfile> ContentProfiles => CurrentFeeds?.ContentProfiles.Items ?? [];

    /// <summary>Stamp of the loaded content profiles page.</summary>
    public StateStamp? ContentProfilesStamp => CurrentFeeds?.ContentProfiles.Stamp;

    /// <summary>Cursor for the next content profiles page, when one exists.</summary>
    public string? ContentProfilesNextCursor => CurrentFeeds?.ContentProfiles.NextCursor;

    /// <summary>Whether another content profiles page can be requested.</summary>
    public bool ContentProfilesHasMore => CurrentFeeds?.ContentProfiles.HasMore ?? false;

    /// <summary>Whether the content profiles first page is loading.</summary>
    public bool IsLoadingContentProfiles => CurrentFeeds?.ContentProfiles.IsLoading ?? false;

    /// <summary>Whether an additional content profiles page is loading.</summary>
    public bool IsLoadingMoreContentProfiles => CurrentFeeds?.ContentProfiles.IsLoadingMore ?? false;

    /// <summary>Whether loaded content profiles are being refreshed in place.</summary>
    public bool IsRefreshingContentProfiles
    {
        get
        {
            var feed = CurrentFeeds?.ContentProfiles;
            return feed is not null && feed.Stamp is not null && feed.IsLoading;
        }
    }

    /// <summary>Whether a content profiles page has been committed for the current stamp.</summary>
    public bool HasLoadedContentProfiles => CurrentFeeds?.ContentProfiles.Stamp is not null;

    /// <summary>Whether a loaded content profiles page is empty without an error.</summary>
    public bool IsContentProfilesEmpty
    {
        get
        {
            var feed = CurrentFeeds?.ContentProfiles;
            return feed is not null
                && feed.Stamp is not null
                && feed.Items.Count == 0
                && feed.Error is null
                && !feed.IsLoading
                && !feed.IsLoadingMore;
        }
    }

    /// <summary>Last presented content profiles load error.</summary>
    public PresentedError? ContentProfilesError => CurrentFeeds?.ContentProfiles.Error;

    /// <summary>Whether the content profile section is unavailable for this game rather than a
    /// fatal failure.</summary>
    public bool IsContentProfilesUnavailable => IsContentUnavailable(ContentProfilesError?.Code);

    /// <summary>Paged managed content update statuses in page order.</summary>
    public IReadOnlyList<ContentUpdateStatus> ContentUpdates => CurrentFeeds?.ContentUpdates.Items ?? [];

    /// <summary>Stamp of the loaded content update statuses page.</summary>
    public StateStamp? ContentUpdatesStamp => CurrentFeeds?.ContentUpdates.Stamp;

    /// <summary>Cursor for the next content update statuses page, when one exists.</summary>
    public string? ContentUpdatesNextCursor => CurrentFeeds?.ContentUpdates.NextCursor;

    /// <summary>Whether another content update statuses page can be requested.</summary>
    public bool ContentUpdatesHasMore => CurrentFeeds?.ContentUpdates.HasMore ?? false;

    /// <summary>Whether the content update statuses first page is loading.</summary>
    public bool IsLoadingContentUpdates => CurrentFeeds?.ContentUpdates.IsLoading ?? false;

    /// <summary>Whether an additional content update statuses page is loading.</summary>
    public bool IsLoadingMoreContentUpdates => CurrentFeeds?.ContentUpdates.IsLoadingMore ?? false;

    /// <summary>Whether loaded content update statuses are being refreshed in place.</summary>
    public bool IsRefreshingContentUpdates
    {
        get
        {
            var feed = CurrentFeeds?.ContentUpdates;
            return feed is not null && feed.Stamp is not null && feed.IsLoading;
        }
    }

    /// <summary>Whether a content update statuses page has been committed for the current stamp.</summary>
    public bool HasLoadedContentUpdates => CurrentFeeds?.ContentUpdates.Stamp is not null;

    /// <summary>Whether a loaded content update statuses page is empty without an error.</summary>
    public bool IsContentUpdatesEmpty
    {
        get
        {
            var feed = CurrentFeeds?.ContentUpdates;
            return feed is not null
                && feed.Stamp is not null
                && feed.Items.Count == 0
                && feed.Error is null
                && !feed.IsLoading
                && !feed.IsLoadingMore;
        }
    }

    /// <summary>Last presented content update statuses load error.</summary>
    public PresentedError? ContentUpdatesError => CurrentFeeds?.ContentUpdates.Error;

    /// <summary>Whether managed content updates are unavailable for this runtime.</summary>
    public bool IsContentUpdatesUnavailable => IsContentUpdatesUnavailableError(ContentUpdatesError?.Code);

    /// <summary>Selected content profile instance id, preserved across refreshes while it exists.</summary>
    public string? SelectedInstanceId
    {
        get { lock (_gate) return _selectedInstanceId; }
    }

    /// <summary>Deployment state for the selected instance, or null before load or after failure.</summary>
    public ContentDeploymentState? DeploymentState
    {
        get { lock (_gate) return _deployment; }
    }

    /// <summary>Last presented deployment state load error.</summary>
    public PresentedError? DeploymentError
    {
        get { lock (_gate) return _deploymentError; }
    }

    /// <summary>Whether the deployment state request is in flight.</summary>
    public bool IsLoadingDeployment
    {
        get { lock (_gate) return _isLoadingDeployment; }
    }

    /// <summary>Whether a deployment state was committed for the selected instance.</summary>
    public bool HasLoadedDeployment
    {
        get { lock (_gate) return _hasLoadedDeployment; }
    }

    /// <summary>Whether deployment inspection is unavailable for this game or instance.</summary>
    public bool IsDeploymentUnavailable => IsDeploymentUnavailableError(DeploymentError?.Code);

    /// <summary>Read-only launch command derived from the selected game, target and identity.
    /// It carries no approval or consent.</summary>
    public LaunchCommand? DefaultLaunchCommand
    {
        get
        {
            lock (_gate)
                return BuildDefaultLaunchCommandLocked();
        }
    }

    /// <summary>Last read-only launch plan returned by the host, or null.</summary>
    public LaunchPlanView? LaunchPreview
    {
        get { lock (_gate) return _launchPreview; }
    }

    /// <summary>Launch command that produced <see cref="LaunchPreview"/>.</summary>
    public LaunchCommand? LaunchPreviewCommand
    {
        get { lock (_gate) return _launchPreviewCommand; }
    }

    /// <summary>Last presented launch preview error.</summary>
    public PresentedError? PreviewError
    {
        get { lock (_gate) return _previewError; }
    }

    /// <summary>Whether a read-only launch preview request is in flight.</summary>
    public bool IsLoadingPreview
    {
        get { lock (_gate) return _isLoadingPreview; }
    }

    /// <summary>Whether the preview is stale because state changed since planning or because the
    /// command inputs changed. A stale preview must be re-planned before any later apply.</summary>
    public bool IsLaunchPreviewStale
    {
        get
        {
            lock (_gate)
            {
                if (_launchPreview is null)
                    return false;
                if (_launchPreviewCommand is null)
                    return true;
                if (_launchPreviewDefaultInputs != BuildDefaultLaunchCommandLocked())
                    return true;
                if (_state is null)
                    return false;
                return _state.CurrentStamp is not { } current
                    || _previewStamp is not { } planned
                    || planned != current
                    || _previewResetVersion != _state.ResetVersion;
            }
        }
    }

    /// <summary>Whether the current preview is applicable and fresh. Read-only: applying is not
    /// part of this surface.</summary>
    public bool CanUseLaunchPreview =>
        LaunchPreview?.CanApply == true
        && !IsLaunchPreviewStale
        && !IsLoadingPreview;

    /// <summary>Selects a game and loads its card and workspace sections. Selecting the already
    /// loaded game returns immediately; concurrent calls join the active load.</summary>
    public async Task SelectGameAsync(string gameId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ct.ThrowIfCancellationRequested();
        WorkspaceFeeds? oldFeeds = null;
        TaskCompletionSource? oldCompletion = null;
        PendingWorkspace? started = null;
        Task loadTask;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!string.Equals(_gameId, gameId, StringComparison.Ordinal))
            {
                oldFeeds = _feeds;
                oldCompletion = _workspaceCompletion;
                CancelCts(_workspaceCts);
                CancelCts(_cardCts);
                CancelCts(_deploymentCts);
                CancelCts(_previewCts);
                _workspaceGeneration++;
                _cardGeneration++;
                _deploymentGeneration++;
                _previewGeneration++;
                _workspaceCts = null;
                _workspaceCompletion = null;
                _activeWorkspaceLoad = Task.CompletedTask;
                _cardCts = null;
                _deploymentCts = null;
                _previewCts = null;
                _feeds = new WorkspaceFeeds(this, gameId);
                _gameId = gameId;
                ResetSelectionLocked();
                _selectedTargetId = _pendingTargetId;
                _targetContentSyncId = _pendingTargetId;
                _selectedTargetExplicit = false;
                _pendingTargetId = null;
                started = PrepareWorkspaceLoadLocked(force: false, ct);
                loadTask = started.Value.Completion.Task;
            }
            else if (_workspaceLoaded && _game is not null)
            {
                return;
            }
            else if (_workspaceCompletion is { Task.IsCompleted: false })
            {
                loadTask = _activeWorkspaceLoad;
            }
            else
            {
                started = PrepareWorkspaceLoadLocked(force: false, ct);
                loadTask = started.Value.Completion.Task;
            }
        }
        oldCompletion?.TrySetResult();
        if (oldFeeds is not null)
            oldFeeds.DisposeAsync().AsTask().GetAwaiter().GetResult();
        SyncDiagnosticsTarget();
        if (started is { } pending)
            LaunchWorkspaceLoad(pending);
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forces a fresh read of the selected game card and workspace sections, replacing an
    /// in-flight load. Selection of target and instance is preserved when they still exist.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PendingWorkspace pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_feeds is null || _gameId is null)
                return;
            pending = PrepareWorkspaceLoadLocked(force: true, ct);
        }
        LaunchWorkspaceLoad(pending);
        await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Clears the selected game and all workspace state, cancelling in-flight loads.</summary>
    public void ClearSelection()
    {
        WorkspaceFeeds? oldFeeds;
        TaskCompletionSource? oldCompletion;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            oldFeeds = _feeds;
            oldCompletion = _workspaceCompletion;
            CancelAllLoadsLocked();
            _workspaceGeneration++;
            _cardGeneration++;
            _deploymentGeneration++;
            _previewGeneration++;
            _feeds = null;
            _gameId = null;
            _pendingTargetId = null;
            _workspaceCts = null;
            _workspaceCompletion = null;
            _activeWorkspaceLoad = Task.CompletedTask;
            _cardCts = null;
            _deploymentCts = null;
            _previewCts = null;
            ResetSelectionLocked();
        }
        oldCompletion?.TrySetResult();
        if (oldFeeds is not null)
            oldFeeds.DisposeAsync().AsTask().GetAwaiter().GetResult();
        SyncDiagnosticsTarget();
        RaiseChanged();
    }

    /// <summary>Loads or retries the targets first page for the selected game.</summary>
    public async Task LoadTargetsAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().Targets;
        await feed.LoadFirstAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next targets page, resetting to the first page on a stale stamp or cursor.</summary>
    public async Task LoadMoreTargetsAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().Targets;
        await feed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads or retries the checkpoints first page for the selected game.</summary>
    public async Task LoadCheckpointsAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().Checkpoints;
        await feed.LoadFirstAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next checkpoints page, resetting to the first page on a stale stamp or cursor.</summary>
    public async Task LoadMoreCheckpointsAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().Checkpoints;
        await feed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads or retries the content profiles first page for the selected game.</summary>
    public async Task LoadContentProfilesAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().ContentProfiles;
        await feed.LoadFirstAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next content profiles page, resetting to the first page on a stale stamp or cursor.</summary>
    public async Task LoadMoreContentProfilesAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().ContentProfiles;
        await feed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads or retries the content update statuses first page for the selected game.</summary>
    public async Task LoadContentUpdatesAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().ContentUpdates;
        await feed.LoadFirstAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next content update statuses page, resetting to the first page on a stale stamp or cursor.</summary>
    public async Task LoadMoreContentUpdatesAsync(CancellationToken ct = default)
    {
        var feed = RequireFeed().ContentUpdates;
        await feed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Selects a local target for the next game workspace load without persisting it.
    /// The target is applied only when it exists in the loaded targets; otherwise the normal
    /// active/first fallback applies.</summary>
    public void PreselectTarget(string? targetId)
    {
        if (targetId is not null && string.IsNullOrWhiteSpace(targetId))
            throw new ArgumentException("A target id must not be empty.", nameof(targetId));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pendingTargetId = targetId;
        }
    }

    /// <summary>Selects a target for the workspace and the default launch preview without
    /// starting any operation. When a loaded content profile has the same instance id as the
    /// target, the content context, deployment state and diagnostics follow the target. A target
    /// that is missing from the loaded targets is kept as the explicit request but never replaced
    /// with another target or profile, and never produces a default launch command.</summary>
    public void SelectTarget(string? targetId)
    {
        if (targetId is not null && string.IsNullOrWhiteSpace(targetId))
            throw new ArgumentException("A target id must not be empty.", nameof(targetId));
        bool changed;
        bool syncChanged;
        WorkspaceFeeds? syncFeeds = null;
        WorkspaceFeeds? startDeployment = null;
        string? startInstance = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = !string.Equals(_selectedTargetId, targetId, StringComparison.Ordinal);
            if (changed)
            {
                _selectedTargetId = targetId;
                _selectedTargetExplicit = true;
                _targetContentSyncId = targetId;
                ClearPreviewLocked();
            }
            else
            {
                _selectedTargetExplicit = true;
            }
            syncChanged = ApplyTargetContentSyncLocked(ref startDeployment, ref startInstance);
            if (syncChanged)
                syncFeeds = _feeds;
            if (changed || syncChanged)
                RefreshWorkspaceLoadedLocked();
        }
        if (syncChanged && syncFeeds is not null)
            ReloadContentUpdatesForSelection(syncFeeds);
        if (startDeployment is not null && startInstance is not null)
        {
            _ = ObserveBackground(LoadDeploymentCoreAsync(
                startDeployment,
                startDeployment.GameId,
                startInstance,
                force: true,
                CancellationToken.None));
        }
        if (changed || syncChanged)
        {
            SyncDiagnosticsTarget();
            RaiseChanged();
        }
    }

    /// <summary>Selects a content profile instance and clears the previous deployment state and
    /// preview. Pass null to clear the instance selection.</summary>
    public void SelectInstance(string? instanceId)
    {
        if (instanceId is not null && string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("An instance id must not be empty.", nameof(instanceId));
        bool changed;
        WorkspaceFeeds? feeds = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (instanceId is not null && _feeds is null)
                throw new InvalidOperationException("Select a game before selecting an instance.");
            _targetContentSyncId = null;
            changed = !string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal);
            if (changed)
            {
                _selectedInstanceId = instanceId;
                _deploymentRequested = instanceId is not null;
                ClearPreviewLocked();
                ClearDeploymentLocked(markNeedsReload: instanceId is not null);
                RefreshWorkspaceLoadedLocked();
                feeds = _feeds;
            }
        }
        if (changed)
        {
            if (feeds is not null)
                ReloadContentUpdatesForSelection(feeds);
            SyncDiagnosticsTarget();
            RaiseChanged();
        }
    }

    /// <summary>Selects a content profile instance and loads its readonly deployment state.</summary>
    public async Task SelectInstanceAsync(string instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ct.ThrowIfCancellationRequested();
        WorkspaceFeeds feeds;
        bool alreadyLoaded;
        bool selectionChanged = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            feeds = _feeds ?? throw new InvalidOperationException(
                "Select a game before selecting an instance.");
            _targetContentSyncId = null;
            if (!string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal))
            {
                _selectedInstanceId = instanceId;
                _deploymentRequested = true;
                ClearPreviewLocked();
                ClearDeploymentLocked(markNeedsReload: false);
                RefreshWorkspaceLoadedLocked();
                selectionChanged = true;
            }
            else
            {
                _deploymentRequested = true;
            }
            alreadyLoaded = _hasLoadedDeployment
                && _deploymentError is null
                && !_isLoadingDeployment;
        }
        if (selectionChanged)
            ReloadContentUpdatesForSelection(feeds);
        SyncDiagnosticsTarget();
        RaiseChanged();
        if (alreadyLoaded)
            return;
        await LoadDeploymentCoreAsync(feeds, feeds.GameId, instanceId, force: true, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Forces a fresh read of the selected instance's deployment state.</summary>
    public async Task LoadDeploymentStateAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WorkspaceFeeds feeds;
        string instanceId;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            feeds = _feeds ?? throw new InvalidOperationException(
                "Select a game before loading deployment state.");
            instanceId = _selectedInstanceId
                ?? throw new InvalidOperationException(
                    "Select a content instance before loading deployment state.");
            _deploymentRequested = true;
            _deploymentNeedsReload = false;
        }
        await LoadDeploymentCoreAsync(feeds, feeds.GameId, instanceId, force: true, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Requests the read-only launch preview for the current default launch command. The
    /// host validates and describes the launch without starting any process.</summary>
    public Task<LaunchPlanView?> PreviewLaunchAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LaunchCommand? command;
        bool notify = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            command = BuildDefaultLaunchCommandLocked();
            if (command is null)
            {
                ClearPreviewLocked();
                _previewError = ErrorPresenter.Present(new ApiError(
                    DesktopErrorCodes.LaunchTargetRequired,
                    "Select a game target before previewing a launch."));
                notify = true;
            }
        }
        if (notify)
        {
            RaiseChanged();
            return Task.FromResult<LaunchPlanView?>(null);
        }
        return PreviewLaunchAsync(command!, ct);
    }

    /// <summary>Requests a read-only launch preview for an explicit command targeting the selected
    /// game. No consent grant is created and no launch is started.</summary>
    public async Task<LaunchPlanView?> PreviewLaunchAsync(
        LaunchCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ct.ThrowIfCancellationRequested();
        long generation;
        CancellationTokenSource cts;
        StateStamp? beforeStamp;
        long beforeReset;
        string gameId;
        LaunchCommand? defaultInputs;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_feeds is null || _gameId is null)
                throw new InvalidOperationException("Select a game before previewing a launch.");
            if (!string.Equals(command.GameId, _gameId, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "The launch command must target the selected game.",
                    nameof(command));
            }
            defaultInputs = BuildDefaultLaunchCommandLocked();
            CancelCts(_previewCts);
            _previewGeneration++;
            generation = _previewGeneration;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _previewCts = cts;
            _isLoadingPreview = true;
            _previewError = null;
            _launchPreview = null;
            _launchPreviewCommand = null;
            _launchPreviewDefaultInputs = null;
            _previewStamp = null;
            beforeStamp = _state?.CurrentStamp;
            beforeReset = _state?.ResetVersion ?? 0;
            gameId = _gameId;
        }
        RaiseChanged();
        var token = cts.Token;
        try
        {
            var plan = await _api.PreviewLaunchAsync(command, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool changed = false;
            lock (_gate)
            {
                if (_disposed
                    || _feeds is null
                    || generation != _previewGeneration
                    || !string.Equals(_gameId, gameId, StringComparison.Ordinal))
                {
                    return null;
                }
                _launchPreview = plan;
                _launchPreviewCommand = command;
                _launchPreviewDefaultInputs = defaultInputs;
                _previewStamp = beforeStamp;
                _previewResetVersion = beforeReset;
                _previewError = null;
                _isLoadingPreview = false;
                if (ReferenceEquals(_previewCts, cts))
                    _previewCts = null;
                changed = true;
            }
            if (changed)
                RaiseChanged();
            return plan;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            bool current;
            lock (_gate)
            {
                current = !_disposed
                    && _feeds is not null
                    && generation == _previewGeneration
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    && ReferenceEquals(_previewCts, cts);
                if (current)
                {
                    _isLoadingPreview = false;
                    _previewCts = null;
                }
            }
            if (current)
            {
                RaiseChanged();
                throw;
            }
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            bool current;
            lock (_gate)
            {
                current = !_disposed
                    && _feeds is not null
                    && generation == _previewGeneration
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    && ReferenceEquals(_previewCts, cts);
                if (current)
                {
                    _previewError = ErrorPresenter.Present(exception);
                    _isLoadingPreview = false;
                    _previewCts = null;
                }
            }
            if (current)
                RaiseChanged();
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
        WorkspaceFeeds? feeds;
        TaskCompletionSource? completion;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            feeds = _feeds;
            completion = _workspaceCompletion;
            CancelAllLoadsLocked();
            _workspaceGeneration++;
            _cardGeneration++;
            _deploymentGeneration++;
            _previewGeneration++;
            _feeds = null;
            _gameId = null;
            _pendingTargetId = null;
            _workspaceCts = null;
            _workspaceCompletion = null;
            _activeWorkspaceLoad = Task.CompletedTask;
            _cardCts = null;
            _deploymentCts = null;
            _previewCts = null;
            ResetSelectionLocked();
        }
        completion?.TrySetCanceled();
        if (feeds is not null)
            feeds.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (_state is not null)
        {
            _state.CatalogChanged -= OnCatalogChanged;
            _state.ResyncRequired -= OnResyncRequired;
            _state.DomainInvalidated -= OnDomainInvalidated;
            _state.StampChanged -= OnStampChanged;
        }
        Diagnostics.Changed -= OnDiagnosticsChanged;
        Diagnostics.Dispose();
        _cache?.Dispose();
    }

    private WorkspaceFeeds? CurrentFeeds
    {
        get
        {
            lock (_gate)
                return _feeds;
        }
    }

    private WorkspaceFeeds RequireFeed()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _feeds ?? throw new InvalidOperationException("Select a game first.");
        }
    }

    private void ResetSelectionLocked()
    {
        _game = null;
        _gameStamp = null;
        _gameError = null;
        _isLoadingGame = false;
        _hasLoadedGame = false;
        _workspaceLoaded = false;
        _selectedTargetId = null;
        _targetContentSyncId = null;
        _selectedTargetExplicit = false;
        _selectedInstanceId = null;
        _deployment = null;
        _deploymentError = null;
        _isLoadingDeployment = false;
        _hasLoadedDeployment = false;
        _deploymentRequested = false;
        _deploymentNeedsReload = false;
        _launchPreview = null;
        _launchPreviewCommand = null;
        _launchPreviewDefaultInputs = null;
        _previewError = null;
        _isLoadingPreview = false;
        _previewStamp = null;
        _previewResetVersion = 0;
        _workspaceSignal = null;
        _lastResetVersion = _state?.ResetVersion ?? -1;
    }

    private PendingWorkspace PrepareWorkspaceLoadLocked(bool force, CancellationToken ct)
    {
        CancelCts(_workspaceCts);
        _workspaceSignal = null;
        _workspaceGeneration++;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workspaceCts = cts;
        _workspaceCompletion = completion;
        _activeWorkspaceLoad = completion.Task;
        _workspaceLoaded = false;
        _isLoadingGame = true;
        _gameError = null;
        var feeds = _feeds!;
        if (force)
        {
            _cache?.Invalidate(feeds.CardDescriptor.Key);
        }
        return new PendingWorkspace(
            _workspaceGeneration,
            cts,
            completion,
            force,
            feeds,
            _gameId!);
    }

    private void LaunchWorkspaceLoad(PendingWorkspace pending)
    {
        RaiseChanged();
        _ = ExecuteWorkspaceLoadAsync(pending);
    }

    private async Task ExecuteWorkspaceLoadAsync(PendingWorkspace pending)
    {
        var token = pending.Cts.Token;
        var canceled = false;
        Exception? failure = null;
        try
        {
            var cardLoaded = await ReloadCardAsync(
                pending.Feeds,
                pending.GameId,
                pending.Force,
                token).ConfigureAwait(false);
            if (!cardLoaded)
            {
                FinishWorkspaceLoad(pending, canceled: false, failure: null);
                return;
            }
            await Task.WhenAll(
                pending.Feeds.Targets.LoadFirstAsync(token),
                pending.Feeds.Checkpoints.LoadFirstAsync(token),
                pending.Feeds.ContentProfiles.LoadFirstAsync(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Content update cache entries are keyed by game and instance id. Resolve the
            // selected content profile first so the first query carries the exact instance.
            await Task.WhenAll(
                pending.Feeds.ContentUpdates.LoadFirstAsync(token),
                LoadDeploymentAfterSectionsAsync(pending, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await WaitForWorkspaceSettledAsync(pending, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failure = exception;
        }
        FinishWorkspaceLoad(pending, canceled, failure);
    }

    private void FinishWorkspaceLoad(
        PendingWorkspace pending,
        bool canceled,
        Exception? failure)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && pending.Generation == _workspaceGeneration
                && ReferenceEquals(_workspaceCompletion, pending.Completion)
                && ReferenceEquals(_feeds, pending.Feeds)
                && string.Equals(_gameId, pending.GameId, StringComparison.Ordinal);
            if (current)
            {
                if (failure is not null)
                {
                    _gameError ??= ErrorPresenter.Present(failure);
                    _isLoadingGame = false;
                }
                else if (canceled)
                {
                    _isLoadingGame = false;
                }
                _workspaceCts = null;
                _workspaceCompletion = null;
                _activeWorkspaceLoad = Task.CompletedTask;
                RefreshWorkspaceLoadedLocked();
            }
        }
        pending.Cts.Dispose();
        if (current)
            RaiseChanged();
        if (canceled)
            pending.Completion.TrySetCanceled(CancellationToken.None);
        else
            pending.Completion.TrySetResult();
    }

    private async Task WaitForWorkspaceSettledAsync(PendingWorkspace pending, CancellationToken token)
    {
        while (true)
        {
            Task? signal = null;
            WorkspaceFeeds? startDeployment = null;
            string? startInstance = null;
            lock (_gate)
            {
                if (_disposed
                    || pending.Generation != _workspaceGeneration
                    || !ReferenceEquals(_feeds, pending.Feeds)
                    || !string.Equals(_gameId, pending.GameId, StringComparison.Ordinal))
                {
                    return;
                }
                if ((_gameError is not null && !_isLoadingGame)
                    || IsWorkspaceSettledLocked())
                {
                    return;
                }
                if (_deploymentRequested
                    && _deploymentNeedsReload
                    && _selectedInstanceId is { } instance
                    && IsFeedSettled(pending.Feeds.ContentProfiles)
                    && pending.Feeds.ContentProfiles.Error is null
                    && !_isLoadingDeployment)
                {
                    _deploymentNeedsReload = false;
                    _isLoadingDeployment = true;
                    startDeployment = pending.Feeds;
                    startInstance = instance;
                }
                else
                {
                    _workspaceSignal ??= new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    signal = _workspaceSignal.Task;
                }
            }
            if (startDeployment is not null && startInstance is not null)
            {
                await LoadDeploymentCoreAsync(
                    startDeployment,
                    startDeployment.GameId,
                    startInstance,
                    force: true,
                    token).ConfigureAwait(false);
                continue;
            }
            await signal!.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private static QueryDescriptor DeploymentDescriptor(string gameId, string instanceId) => new(
        new QueryKey("game-deployment", $"{gameId}|{instanceId}"),
        ["content", "games"],
        GameId: gameId,
        InstanceId: instanceId);

    private void ReloadDeploymentForInvalidation(WorkspaceFeeds feeds)
    {
        string? startInstance = null;
        lock (_gate)
        {
            if (_disposed
                || !ReferenceEquals(_feeds, feeds)
                || !_deploymentRequested
                || _selectedInstanceId is not { } selected)
            {
                return;
            }
            if (_isLoadingDeployment)
            {
                _deploymentNeedsReload = true;
                return;
            }
            _deploymentNeedsReload = false;
            _isLoadingDeployment = true;
            startInstance = selected;
        }
        if (startInstance is not null)
        {
            _ = ObserveBackground(LoadDeploymentCoreAsync(
                feeds,
                feeds.GameId,
                startInstance,
                force: true,
                CancellationToken.None));
        }
    }

    private async Task<bool> ReloadCardAsync(
        WorkspaceFeeds feeds,
        string gameId,
        bool force,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CancellationTokenSource? previous;
        CancellationTokenSource cts;
        long generation;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_feeds, feeds))
                return false;
            previous = _cardCts;
            _cardGeneration++;
            generation = _cardGeneration;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _cardCts = cts;
            _isLoadingGame = true;
            _gameError = null;
            if (force)
                _cache?.Invalidate(feeds.CardDescriptor.Key);
        }
        CancelCts(previous);
        var token = cts.Token;
        try
        {
            var card = await LoadCardAsync(feeds, gameId, force, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed
                    || !ReferenceEquals(_feeds, feeds)
                    || !string.Equals(_gameId, gameId, StringComparison.Ordinal))
                {
                    return false;
                }
                if (generation != _cardGeneration)
                    return true;
                _game = card;
                _gameStamp = new StateStamp(
                    card.CatalogGeneration,
                    card.StateRevision,
                    card.DaemonEpoch);
                _hasLoadedGame = true;
                _gameError = null;
                _isLoadingGame = false;
                if (ReferenceEquals(_cardCts, cts))
                    _cardCts = null;
                RefreshWorkspaceLoadedLocked();
            }
            // The target feed can finish before the game declares its preferred kind.
            if (card.Capabilities?.Workspace is not null)
                OnTargetsChanged(feeds);
            else
                RaiseChanged();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            bool sameContext;
            bool current;
            lock (_gate)
            {
                sameContext = !_disposed
                    && ReferenceEquals(_feeds, feeds)
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal);
                current = sameContext
                    && generation == _cardGeneration
                    && ReferenceEquals(_cardCts, cts);
                if (current)
                {
                    _isLoadingGame = false;
                    _cardCts = null;
                    RefreshWorkspaceLoadedLocked();
                }
            }
            if (current)
            {
                RaiseChanged();
                throw;
            }
            return sameContext;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            bool sameContext;
            bool current;
            lock (_gate)
            {
                sameContext = !_disposed
                    && ReferenceEquals(_feeds, feeds)
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal);
                current = sameContext
                    && generation == _cardGeneration
                    && ReferenceEquals(_cardCts, cts);
                if (current)
                {
                    if (exception is ApiException api
                        && api.Error.Code is ApiErrorCodes.StaleCursor or ApiErrorCodes.InvalidCursor)
                    {
                        _cache?.Invalidate(feeds.CardDescriptor.Key);
                    }
                    _gameError = ErrorPresenter.Present(exception);
                    _isLoadingGame = false;
                    _cardCts = null;
                    _game = null;
                    _gameStamp = null;
                    _hasLoadedGame = false;
                    _workspaceLoaded = false;
                    RefreshWorkspaceLoadedLocked();
                }
            }
            if (current)
            {
                RaiseChanged();
                return false;
            }
            return sameContext;
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task<GameCard> LoadCardAsync(
        WorkspaceFeeds feeds,
        string gameId,
        bool force,
        CancellationToken token)
    {
        if (_cache is not null)
        {
            if (force)
                _cache.Invalidate(feeds.CardDescriptor.Key);
            return await _cache.GetOrLoadAsync(
                feeds.CardDescriptor,
                async cacheToken =>
                {
                    var card = await _api.GetGameAsync(gameId, cacheToken).ConfigureAwait(false);
                    ValidateCardStamp(card);
                    return card;
                },
                token).ConfigureAwait(false);
        }
        var direct = await _api.GetGameAsync(gameId, token).ConfigureAwait(false);
        ValidateCardStamp(direct);
        return direct;
    }

    private void ValidateCardStamp(GameCard card)
    {
        if (_state?.CurrentStamp is not { } current)
            return;
        var stamp = new StateStamp(
            card.CatalogGeneration,
            card.StateRevision,
            card.DaemonEpoch);
        if (!stamp.SameEpoch(current))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.StaleCursor,
                "The game card belongs to a stale catalog generation or daemon epoch."));
        }
    }

    private async Task LoadDeploymentAfterSectionsAsync(
        PendingWorkspace pending,
        CancellationToken token)
    {
        WorkspaceFeeds feeds;
        string? instanceId;
        lock (_gate)
        {
            if (_disposed
                || pending.Generation != _workspaceGeneration
                || !ReferenceEquals(_feeds, pending.Feeds)
                || !string.Equals(_gameId, pending.GameId, StringComparison.Ordinal))
            {
                return;
            }
            feeds = pending.Feeds;
            instanceId = _selectedInstanceId;
            if (instanceId is null)
                return;
            _deploymentRequested = true;
            _deploymentNeedsReload = false;
        }
        await LoadDeploymentCoreAsync(
            feeds,
            feeds.GameId,
            instanceId,
            pending.Force,
            token).ConfigureAwait(false);
    }

    private async Task LoadDeploymentCoreAsync(
        WorkspaceFeeds feeds,
        string gameId,
        string instanceId,
        bool force,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var descriptor = DeploymentDescriptor(gameId, instanceId);
        CancellationTokenSource? previous;
        CancellationTokenSource cts;
        long generation;
        lock (_gate)
        {
            if (_disposed
                || !ReferenceEquals(_feeds, feeds)
                || !string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal))
            {
                return;
            }
            previous = _deploymentCts;
            _deploymentGeneration++;
            generation = _deploymentGeneration;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _deploymentCts = cts;
            _isLoadingDeployment = true;
            _deploymentError = null;
            _deploymentNeedsReload = false;
            if (force)
                _cache?.Invalidate(descriptor.Key);
        }
        CancelCts(previous);
        var token = cts.Token;
        try
        {
            var state = await FetchDeploymentAsync(descriptor, gameId, instanceId, force, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool changed = false;
            lock (_gate)
            {
                if (_disposed
                    || generation != _deploymentGeneration
                    || !ReferenceEquals(_feeds, feeds)
                    || !string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    || !string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal))
                {
                    return;
                }
                _deployment = state;
                _deploymentError = null;
                _hasLoadedDeployment = true;
                _isLoadingDeployment = false;
                _deploymentNeedsReload = false;
                if (ReferenceEquals(_deploymentCts, cts))
                    _deploymentCts = null;
                RefreshWorkspaceLoadedLocked();
                changed = true;
            }
            if (changed)
                RaiseChanged();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            bool sameContext;
            bool current;
            lock (_gate)
            {
                sameContext = !_disposed
                    && ReferenceEquals(_feeds, feeds)
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    && string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal);
                current = sameContext
                    && generation == _deploymentGeneration
                    && ReferenceEquals(_deploymentCts, cts);
                if (current)
                {
                    _isLoadingDeployment = false;
                    _deploymentCts = null;
                    RefreshWorkspaceLoadedLocked();
                }
            }
            if (current)
            {
                RaiseChanged();
                throw;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            bool sameContext;
            bool current;
            lock (_gate)
            {
                sameContext = !_disposed
                    && ReferenceEquals(_feeds, feeds)
                    && string.Equals(_gameId, gameId, StringComparison.Ordinal)
                    && string.Equals(_selectedInstanceId, instanceId, StringComparison.Ordinal);
                current = sameContext
                    && generation == _deploymentGeneration
                    && ReferenceEquals(_deploymentCts, cts);
                if (current)
                {
                    if (exception is ApiException api
                        && api.Error.Code is ApiErrorCodes.StaleCursor or ApiErrorCodes.InvalidCursor)
                    {
                        _cache?.Invalidate(descriptor.Key);
                    }
                    _deploymentError = ErrorPresenter.Present(exception);
                    _isLoadingDeployment = false;
                    _deploymentCts = null;
                    RefreshWorkspaceLoadedLocked();
                }
            }
            if (current)
                RaiseChanged();
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task<ContentDeploymentState> FetchDeploymentAsync(
        QueryDescriptor descriptor,
        string gameId,
        string instanceId,
        bool force,
        CancellationToken token)
    {
        if (_cache is not null)
        {
            if (force)
                _cache.Invalidate(descriptor.Key);
            return await _cache.GetOrLoadAsync(
                descriptor,
                cacheToken => _api.GetDeploymentStateAsync(
                    new DeploymentQuery(instanceId, gameId), cacheToken),
                token).ConfigureAwait(false);
        }
        return await _api.GetDeploymentStateAsync(
            new DeploymentQuery(instanceId, gameId), token).ConfigureAwait(false);
    }

    private void OnFeedChanged(WorkspaceFeeds feeds)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed && ReferenceEquals(_feeds, feeds);
            if (current)
                RefreshWorkspaceLoadedLocked();
        }
        if (current)
            RaiseChanged();
    }

    private void OnContentUpdatesChanged(WorkspaceFeeds feeds)
    {
        bool current;
        bool staleScope = false;
        lock (_gate)
        {
            current = !_disposed && ReferenceEquals(_feeds, feeds);
            if (current)
            {
                RefreshWorkspaceLoadedLocked();
                staleScope = !feeds.ContentUpdates.IsLoading
                    && feeds.ContentUpdates.Stamp is not null
                    && !string.Equals(
                        feeds.ContentUpdates.CommittedTag as string ?? string.Empty,
                        _selectedInstanceId ?? string.Empty,
                        StringComparison.Ordinal);
            }
        }
        if (!current)
            return;
        RaiseChanged();
        if (staleScope)
            feeds.ContentUpdates.Invalidate();
    }

    private void ReloadContentUpdatesForSelection(WorkspaceFeeds feeds)
    {
        bool invalidate;
        bool load;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_feeds, feeds))
                return;
            invalidate = feeds.ContentUpdates.Stamp is not null;
            load = !invalidate
                && (feeds.ContentUpdates.IsLoading || feeds.ContentUpdates.Error is not null);
        }
        if (invalidate)
            feeds.ContentUpdates.Invalidate();
        else if (load)
            _ = ObserveBackground(feeds.ContentUpdates.LoadFirstAsync(CancellationToken.None));
    }

    private async Task<PagedPage<ContentUpdateStatus>> LoadContentUpdatesPageAsync(
        string gameId,
        PageRequest request,
        CancellationToken ct)
    {
        string? instanceId;
        lock (_gate)
        {
            instanceId = !_disposed
                && _feeds is { } feeds
                && string.Equals(feeds.GameId, gameId, StringComparison.Ordinal)
                ? _selectedInstanceId
                : null;
        }
        var page = await _api.QueryContentUpdatesAsync(
            new ContentUpdatesQuery(gameId, instanceId, request),
            ct).ConfigureAwait(false);
        return new PagedPage<ContentUpdateStatus>(page, Tag: instanceId ?? string.Empty);
    }

    private void OnTargetsChanged(WorkspaceFeeds feeds)
    {
        WorkspaceFeeds? startDeployment = null;
        string? startInstance = null;
        bool selectionChanged = false;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_feeds, feeds))
                return;
            if (feeds.Targets.Stamp is not null && _gameId is not null)
            {
                var layout = _game?.Capabilities?.Workspace;
                var items = GameWorkspaceComposer.Shelf(layout, feeds.Targets.Items);
                string? desired = _selectedTargetId;
                if (!_selectedTargetExplicit && !items.Any(target => target.Id == desired))
                {
                    desired = items.Count == 0
                        ? null
                        : (items.FirstOrDefault(target => target.Active) ?? items[0]).Id;
                }
                if (!string.Equals(desired, _selectedTargetId, StringComparison.Ordinal))
                {
                    _selectedTargetId = desired;
                    _targetContentSyncId = layout is null ? null : desired;
                    _selectedTargetExplicit = false;
                    ClearPreviewLocked();
                }
                selectionChanged = ApplyTargetContentSyncLocked(ref startDeployment, ref startInstance);
            }
            RefreshWorkspaceLoadedLocked();
        }
        if (selectionChanged)
            ReloadContentUpdatesForSelection(feeds);
        if (startDeployment is not null && startInstance is not null)
        {
            var instance = startInstance;
            _ = ObserveBackground(LoadDeploymentCoreAsync(
                startDeployment,
                startDeployment.GameId,
                instance,
                force: true,
                CancellationToken.None));
        }
        SyncDiagnosticsTarget();
        RaiseChanged();
    }

    private void OnContentProfilesChanged(WorkspaceFeeds feeds)
    {
        WorkspaceFeeds? startDeployment = null;
        string? startInstance = null;
        bool selectionChanged = false;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_feeds, feeds))
                return;
            var previousInstance = _selectedInstanceId;
            if (feeds.ContentProfiles.Stamp is null)
            {
                if (_deploymentRequested)
                {
                    ClearDeploymentLocked(
                        markNeedsReload: feeds.ContentProfiles.Error is null);
                }
            }
            else
            {
                var items = feeds.ContentProfiles.Items;
                string? desired = _selectedInstanceId;
                if (items.Count == 0)
                {
                    desired = null;
                }
                else if (desired is null
                    || !items.Any(profile =>
                        string.Equals(profile.InstanceId, desired, StringComparison.Ordinal)))
                {
                    desired = (items.FirstOrDefault(profile => profile.IsActive) ?? items[0]).InstanceId;
                }
                if (!string.Equals(desired, _selectedInstanceId, StringComparison.Ordinal))
                {
                    _selectedInstanceId = desired;
                    ClearDeploymentLocked(markNeedsReload: _deploymentRequested);
                }
                if (_deploymentRequested
                    && _deploymentNeedsReload
                    && _selectedInstanceId is { } instance
                    && !_isLoadingDeployment
                    && _workspaceCompletion is not { Task.IsCompleted: false }
                    && IsFeedSettled(feeds.ContentProfiles)
                    && feeds.ContentProfiles.Error is null)
                {
                    _deploymentNeedsReload = false;
                    _isLoadingDeployment = true;
                    startDeployment = feeds;
                    startInstance = instance;
                }
                ApplyTargetContentSyncLocked(ref startDeployment, ref startInstance);
            }
            selectionChanged = !string.Equals(
                previousInstance, _selectedInstanceId, StringComparison.Ordinal);
            RefreshWorkspaceLoadedLocked();
        }
        if (selectionChanged)
            ReloadContentUpdatesForSelection(feeds);
        if (startDeployment is not null && startInstance is not null)
        {
            var instance = startInstance;
            _ = ObserveBackground(LoadDeploymentCoreAsync(
                startDeployment,
                startDeployment.GameId,
                instance,
                force: true,
                CancellationToken.None));
        }
        SyncDiagnosticsTarget();
        RaiseChanged();
    }

    /// <summary>Applies the one-shot content context request made by selecting a target. It only
    /// moves the selected instance when the loaded target exists and a loaded content profile has
    /// exactly the same instance id; a missing target or unavailable/unsatisfied profile feed
    /// leaves the independent content selection untouched.</summary>
    private bool ApplyTargetContentSyncLocked(
        ref WorkspaceFeeds? startDeployment,
        ref string? startInstance)
    {
        if (_targetContentSyncId is null || _feeds is not { } feeds || _gameId is null)
            return false;
        if (_selectedTargetId is null
            || !string.Equals(_targetContentSyncId, _selectedTargetId, StringComparison.Ordinal))
        {
            _targetContentSyncId = null;
            return false;
        }
        var targets = feeds.Targets;
        if (targets.Stamp is null)
        {
            if (targets.Error is not null)
                _targetContentSyncId = null;
            return false;
        }
        if (targets.IsSnapshotStale)
            return false;
        if (FindLoadedTarget(feeds, _gameId, _selectedTargetId) is null)
        {
            if (!targets.HasMore || targets.Error is not null)
                _targetContentSyncId = null;
            return false;
        }
        var profiles = feeds.ContentProfiles;
        if (profiles.Stamp is null)
        {
            if (profiles.Error is not null)
                _targetContentSyncId = null;
            return false;
        }
        if (profiles.IsSnapshotStale)
            return false;
        if (profiles.Error is not null)
        {
            _targetContentSyncId = null;
            return false;
        }
        var match = profiles.Items.FirstOrDefault(profile =>
            string.Equals(profile.GameId, _gameId, StringComparison.Ordinal)
            && string.Equals(profile.InstanceId, _selectedTargetId, StringComparison.Ordinal));
        if (match is null)
        {
            if (!profiles.HasMore)
                _targetContentSyncId = null;
            return false;
        }
        _targetContentSyncId = null;
        if (string.Equals(_selectedInstanceId, match.InstanceId, StringComparison.Ordinal))
        {
            _deploymentRequested = true;
            return false;
        }
        startDeployment = null;
        startInstance = null;
        _selectedInstanceId = match.InstanceId;
        _deploymentRequested = true;
        ClearPreviewLocked();
        ClearDeploymentLocked(markNeedsReload: true);
        if (_workspaceCompletion is not { Task.IsCompleted: false }
            && IsFeedSettled(profiles)
            && !_isLoadingDeployment
            && profiles.Error is null)
        {
            _deploymentNeedsReload = false;
            _isLoadingDeployment = true;
            startDeployment = feeds;
            startInstance = match.InstanceId;
        }
        RefreshWorkspaceLoadedLocked();
        return true;
    }

    private static GameTarget? FindLoadedTarget(
        WorkspaceFeeds feeds,
        string gameId,
        string? targetId) =>
        targetId is null
            ? null
            : feeds.Targets.Items.FirstOrDefault(target =>
                string.Equals(target.Id, targetId, StringComparison.Ordinal)
                && string.Equals(target.GameId, gameId, StringComparison.Ordinal));

    private void OnCatalogChanged(CatalogChangedEvent _) => HandleStateInvalidation(dedupeReset: true);

    private void OnResyncRequired(ResyncRequiredEvent _) => HandleStateInvalidation(dedupeReset: true);

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        WorkspaceFeeds? feeds = null;
        bool cardMatches = false;
        bool deploymentMatches = false;
        lock (_gate)
        {
            if (_disposed || _feeds is null || _gameId is null)
                return;
            if (_game is null && _isLoadingGame)
                return;
            feeds = _feeds;
            cardMatches = feeds.CardDescriptor.Matches(change);
            deploymentMatches = _deploymentRequested
                && _selectedInstanceId is { } instance
                && DeploymentDescriptor(_gameId, instance).Matches(change);
        }
        if (cardMatches)
            InvalidateCardAndReload();
        if (deploymentMatches && feeds is not null)
            ReloadDeploymentForInvalidation(feeds);
    }

    private void OnStampChanged(StateStamp stamp)
    {
        bool invalidate;
        bool hasPreview;
        WorkspaceFeeds? feeds = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            invalidate = _gameStamp is { } loaded && !loaded.SameEpoch(stamp);
            hasPreview = _launchPreview is not null || _isLoadingPreview;
            if (invalidate)
                feeds = _feeds;
        }
        if (invalidate)
        {
            InvalidateCardAndReload();
            if (feeds is not null)
                ReloadDeploymentForInvalidation(feeds);
        }
        else if (hasPreview)
            RaiseChanged();
    }

    private void HandleStateInvalidation(bool dedupeReset)
    {
        bool invalidate = false;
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
            if (_feeds is null || _gameId is null)
                return;
            if (_game is not null || _hasLoadedGame)
            {
                invalidate = true;
            }
            else if (!_isLoadingGame)
            {
                invalidate = true;
            }
            if (invalidate)
            {
                _gameError = null;
                _workspaceLoaded = false;
            }
        }
        if (invalidate)
        {
            InvalidateCardAndReload();
            if (CurrentFeeds is { } feeds)
                ReloadDeploymentForInvalidation(feeds);
        }
        else if (_launchPreview is not null)
            RaiseChanged();
    }

    private void InvalidateCardAndReload()
    {
        WorkspaceFeeds? feeds;
        lock (_gate)
        {
            if (_disposed || _feeds is null || _gameId is null)
                return;
            feeds = _feeds;
            _gameError = null;
            _workspaceLoaded = false;
            CancelCts(_cardCts);
            _cardGeneration++;
            _cardCts = null;
            _isLoadingGame = true;
            SignalWorkspaceChangedLocked();
        }
        RaiseChanged();
        _ = ObserveBackground(ReloadCardAsync(
            feeds,
            feeds.GameId,
            force: true,
            CancellationToken.None));
    }

    private static async Task ObserveBackground(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RefreshWorkspaceLoadedLocked()
    {
        SignalWorkspaceChangedLocked();
        if (_disposed)
        {
            _workspaceLoaded = false;
            return;
        }
        if (_feeds is null || _gameId is null)
        {
            _workspaceLoaded = false;
            return;
        }
        if (_workspaceCompletion is { Task.IsCompleted: false })
            return;
        _workspaceLoaded = IsWorkspaceSettledLocked();
    }

    private bool IsWorkspaceSettledLocked()
    {
        if (_disposed || _feeds is not { } feeds || _gameId is null)
            return false;
        if (_game is null || _gameError is not null || _isLoadingGame)
            return false;
        var settled = IsFeedSettled(feeds.Targets)
            && IsFeedSettled(feeds.Checkpoints)
            && IsFeedSettled(feeds.ContentProfiles)
            && IsFeedSettled(feeds.ContentUpdates);
        if (settled
            && _deploymentRequested
            && _selectedInstanceId is not null
            && feeds.ContentProfiles.Error is null)
        {
            if (_deploymentNeedsReload || _isLoadingDeployment)
            {
                settled = false;
            }
            else if (!_hasLoadedDeployment && _deploymentError is null)
            {
                settled = false;
            }
        }
        return settled;
    }

    private void SignalWorkspaceChangedLocked()
    {
        var signal = _workspaceSignal;
        _workspaceSignal = null;
        signal?.TrySetResult();
    }

    private static bool IsFeedSettled<T>(PagedFeed<T> feed) =>
        !feed.IsLoading
        && !feed.IsLoadingMore
        && (feed.Error is not null || !feed.IsSnapshotStale)
        && (feed.Stamp is not null || feed.Error is not null);

    private void ClearDeploymentLocked(bool markNeedsReload)
    {
        CancelCts(_deploymentCts);
        _deploymentGeneration++;
        _deploymentCts = null;
        _deployment = null;
        _deploymentError = null;
        _hasLoadedDeployment = false;
        _isLoadingDeployment = false;
        _deploymentNeedsReload = markNeedsReload;
    }

    private void ClearPreviewLocked()
    {
        CancelCts(_previewCts);
        _previewGeneration++;
        _previewCts = null;
        ClearPreviewStateOnlyLocked();
    }

    private void ClearPreviewStateOnlyLocked()
    {
        _launchPreview = null;
        _launchPreviewCommand = null;
        _launchPreviewDefaultInputs = null;
        _previewError = null;
        _isLoadingPreview = false;
        _previewStamp = null;
        _previewResetVersion = 0;
    }

    private LaunchCommand? BuildDefaultLaunchCommandLocked()
    {
        if (_gameId is null || _selectedTargetId is null)
            return null;
        if (_feeds is { } feeds && feeds.Targets.Stamp is not null)
        {
            var target = FindLoadedTarget(feeds, _gameId, _selectedTargetId);
            if (target is null || !GameWorkspaceComposer.CanPlay(_game?.Capabilities?.Workspace, target))
                return null;
            return GameWorkspaceComposer.Command(target, _game);
        }
        return new LaunchCommand(
            _gameId,
            _selectedTargetId,
            IdentityId: _game?.SelectedIdentity is { Kind: not LauncherIdentityKinds.Profile } account ? account.Id : null);
    }

    private void CancelAllLoadsLocked()
    {
        CancelCts(_workspaceCts);
        CancelCts(_cardCts);
        CancelCts(_deploymentCts);
        CancelCts(_previewCts);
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

    private static bool IsContentUnavailable(string? code) => code is
        ContentErrorCodes.NoGame
        or ContentErrorCodes.NoInstance
        or ApiErrorCodes.CapabilityUnavailable;

    private static bool IsContentUpdatesUnavailableError(string? code) =>
        code is ApiErrorCodes.CapabilityUnavailable
            or ContentUpdateErrorCodes.NoCapability
            or ContentUpdateErrorCodes.NotOwned;

    private static bool IsDeploymentUnavailableError(string? code) => code is
        ContentDeploymentErrorCodes.NoCapability
        or ContentErrorCodes.NoGame
        or ContentErrorCodes.NoInstance
        or ApiErrorCodes.CapabilityUnavailable;

    private void OnDiagnosticsChanged() => RaiseChanged();

    private void SyncDiagnosticsTarget()
    {
        string? gameId;
        string? instanceId;
        lock (_gate)
        {
            if (_disposed)
            {
                gameId = null;
                instanceId = null;
            }
            else
            {
                gameId = _gameId;
                instanceId = _selectedInstanceId;
            }
        }
        Diagnostics.SetTarget(gameId, instanceId);
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private sealed class WorkspaceFeeds : IAsyncDisposable
    {
        public WorkspaceFeeds(GameWorkspaceViewModel owner, string gameId)
        {
            GameId = gameId;
            CardDescriptor = new QueryDescriptor(
                new QueryKey("game-card", gameId),
                CardDomains,
                GameId: gameId);
            Targets = new PagedFeed<GameTarget>(
                (request, ct) => owner._api.QueryTargetsAsync(
                    new TargetsQuery(GameId: gameId, Page: request),
                    ct),
                target => target.Id,
                owner._pageSize,
                owner._state,
                new QueryDescriptor(
                    new QueryKey("game-targets", gameId),
                    // A module can summarize enabled content in the target picker and shelf.
                    ["targets", "content"],
                    GameId: gameId));
            Checkpoints = new PagedFeed<GameTargetCheckpoint>(
                (request, ct) => owner._api.QueryCheckpointsAsync(
                    new CheckpointQuery(GameId: gameId, Page: request),
                    ct),
                checkpoint => checkpoint.Id,
                owner._pageSize,
                owner._state,
                new QueryDescriptor(
                    new QueryKey("game-checkpoints", gameId),
                    ["checkpoints"],
                    GameId: gameId));
            ContentProfiles = new PagedFeed<ContentProfile>(
                (request, ct) => owner._api.QueryContentProfilesAsync(
                    new ContentProfilesQuery(GameId: gameId, Page: request),
                    ct),
                profile => profile.InstanceId,
                owner._pageSize,
                owner._state,
                new QueryDescriptor(
                    new QueryKey("game-content-profiles", gameId),
                    ["content"],
                    GameId: gameId));
            ContentUpdates = new PagedFeed<ContentUpdateStatus>(
                (request, ct) => owner.LoadContentUpdatesPageAsync(gameId, request, ct),
                status => $"{status.GameId}|{status.InstanceId ?? string.Empty}",
                owner._pageSize,
                owner._state,
                new QueryDescriptor(
                    new QueryKey("game-content-updates", gameId),
                    ["content-updates"],
                    GameId: gameId));
            Targets.Changed += () => owner.OnTargetsChanged(this);
            Checkpoints.Changed += () => owner.OnFeedChanged(this);
            ContentProfiles.Changed += () => owner.OnContentProfilesChanged(this);
            ContentUpdates.Changed += () => owner.OnContentUpdatesChanged(this);
        }

        public string GameId { get; }

        public QueryDescriptor CardDescriptor { get; }

        public PagedFeed<GameTarget> Targets { get; }

        public PagedFeed<GameTargetCheckpoint> Checkpoints { get; }

        public PagedFeed<ContentProfile> ContentProfiles { get; }

        public PagedFeed<ContentUpdateStatus> ContentUpdates { get; }

        public async ValueTask DisposeAsync()
        {
            await Targets.DisposeAsync().ConfigureAwait(false);
            await Checkpoints.DisposeAsync().ConfigureAwait(false);
            await ContentProfiles.DisposeAsync().ConfigureAwait(false);
            await ContentUpdates.DisposeAsync().ConfigureAwait(false);
        }
    }

    private readonly record struct PendingWorkspace(
        long Generation,
        CancellationTokenSource Cts,
        TaskCompletionSource Completion,
        bool Force,
        WorkspaceFeeds Feeds,
        string GameId);
}
