using System.Windows.Input;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.GameWorkspace;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One target row with selection forwarding.</summary>
public sealed class WorkspaceTargetViewModel : ObservableObject
{
    /// <summary>Creates a target projection.</summary>
    public WorkspaceTargetViewModel(GameTarget target, bool selected, Action<string> selectTarget,
        GameWorkspaceLayout? layout)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(selectTarget);
        Target = target;
        Layout = layout;
        Subtitle = GameWorkspaceComposer.Subtitle(layout, target);
        Id = target.Id;
        Name = target.Name;
        Kind = target.Kind.ToString();
        Version = target.Version ?? string.Empty;
        Active = target.Active;
        Installed = target.Installed;
        IsSelected = selected;
        Detail = target.Detail ?? string.Empty;
        SelectCommand = new RelayCommand(() => selectTarget(Id));
    }

    public GameTarget Target { get; }
    public bool CanActivate => Target.Rules.CanSelect && !Active;
    public bool CanMakeDefault => CanActivate && Playable;
    public string ActivationLabel => Playable ? "Make default…" : "Activate…";
    internal GameWorkspaceLayout? Layout { get; }
    public bool Compact => Layout?.Shelf == GameShelfStyle.Compact;
    public bool IsLaunchMode => GameWorkspaceComposer.IsLaunchMode(Target);
    public bool Playable => GameWorkspaceComposer.CanPlay(Layout, Target);
    public string Subtitle { get; }
    public string Tooltip => IsLaunchMode ? $"{Name}  ·  {Detail}" : Active ? $"{Name}  ·  Active" : Name;
    public bool Matches(string query) => Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Layout?.Groupings.Any(g => GameWorkspaceComposer.Value(Target, g.Key)
            .Contains(query, StringComparison.OrdinalIgnoreCase)) == true
        || Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Target id.</summary>
    public string Id { get; }

    /// <summary>Target display name.</summary>
    public string Name { get; }

    /// <summary>Target kind token.</summary>
    public string Kind { get; }

    /// <summary>Target version.</summary>
    public string Version { get; }

    /// <summary>Whether the game reports this target active.</summary>
    public bool Active { get; }

    /// <summary>Whether the target is installed.</summary>
    public bool Installed { get; }

    /// <summary>Whether the workspace currently selects this target.</summary>
    private bool _selected;
    public bool IsSelected { get => _selected; internal set => SetProperty(ref _selected, value); }

    /// <summary>Optional detail text.</summary>
    public string Detail { get; }

    /// <summary>Selects this target for preview and launch.</summary>
    public ICommand SelectCommand { get; }
}

/// <summary>One content profile row.</summary>
public sealed partial class WorkspaceContentProfileViewModel
{
    /// <summary>Creates a content profile projection.</summary>
    public WorkspaceContentProfileViewModel(
        ContentProfile profile,
        bool selected,
        Func<string, Task> selectInstance)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(selectInstance);
        InstanceId = profile.InstanceId;
        DisplayName = profile.DisplayName;
        GameVersion = profile.GameVersion ?? string.Empty;
        IsSelected = selected;
        Profile = profile;
        SelectCommand = new AsyncRelayCommand(() => selectInstance(InstanceId));
    }

    public ContentProfile Profile { get; }

    /// <summary>Instance id.</summary>
    public string InstanceId { get; }

    /// <summary>Profile display name.</summary>
    public string DisplayName { get; }

    /// <summary>Game version.</summary>
    public string GameVersion { get; }

    /// <summary>Whether the workspace selects this instance.</summary>
    public bool IsSelected { get; }

    /// <summary>Content entries.</summary>
    public IReadOnlyList<WorkspaceContentEntryViewModel> Entries => _entries ??= ProjectEntries(Profile);
    private IReadOnlyList<WorkspaceContentEntryViewModel>? _entries;

    /// <summary>Selects this instance and loads its deployment state.</summary>
    public ICommand SelectCommand { get; }
}

/// <summary>One checkpoint row.</summary>
public sealed class WorkspaceCheckpointViewModel
{
    /// <summary>Creates a checkpoint projection.</summary>
    public WorkspaceCheckpointViewModel(GameTargetCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        Id = checkpoint.Id;
        TargetId = checkpoint.TargetId;
        TargetName = checkpoint.TargetName;
        Reason = checkpoint.Reason;
        CreatedAt = Presentation.Timestamp(checkpoint.CreatedAt);
        Summary = $"{checkpoint.Files} {(checkpoint.Files == 1 ? "file" : "files")} · {Presentation.Bytes(checkpoint.Bytes)}";
        WarningsText = string.Join("; ", checkpoint.Warnings);
    }

    /// <summary>Checkpoint id.</summary>
    public string Id { get; }

    /// <summary>Target id.</summary>
    public string TargetId { get; }

    /// <summary>Target name.</summary>
    public string TargetName { get; }

    /// <summary>Creation reason.</summary>
    public string Reason { get; }

    /// <summary>Creation time display.</summary>
    public string CreatedAt { get; }

    /// <summary>Files/bytes summary.</summary>
    public string Summary { get; }

    /// <summary>Warnings text.</summary>
    public string WarningsText { get; }
}

/// <summary>One content update status row.</summary>
public sealed class WorkspaceContentUpdateViewModel
{
    /// <summary>Creates an update status projection.</summary>
    public WorkspaceContentUpdateViewModel(ContentUpdateStatus update)
    {
        ArgumentNullException.ThrowIfNull(update);
        GameId = update.GameId;
        InstanceId = update.InstanceId ?? string.Empty;
        Mode = update.Mode;
        CurrentVersion = update.CurrentVersion ?? string.Empty;
        AvailableVersion = update.AvailableVersion ?? string.Empty;
        Available = update.Available;
        Due = update.Due;
        Summary = Mode == ContentUpdateModes.Manual && !Available
            && CurrentVersion.Length == 0 && AvailableVersion.Length == 0
            ? "Manual updates" : update.Summary;
        Warning = update.Warning ?? string.Empty;
    }

    /// <summary>Game id.</summary>
    public string GameId { get; }

    /// <summary>Instance id.</summary>
    public string InstanceId { get; }

    /// <summary>Update mode.</summary>
    public string Mode { get; }

    /// <summary>Current version.</summary>
    public string CurrentVersion { get; }

    /// <summary>Available version.</summary>
    public string AvailableVersion { get; }

    /// <summary>Whether an update is available.</summary>
    public bool Available { get; }

    /// <summary>Whether an update is due.</summary>
    public bool Due { get; }

    /// <summary>Summary text.</summary>
    public string Summary { get; }

    /// <summary>Warning text.</summary>
    public string Warning { get; }
}

/// <summary>One game fact row.</summary>
public sealed record WorkspaceFactViewModel(string Key, string Value);

/// <summary>UI-thread projection of the game page and its game-owned capabilities.</summary>
public sealed partial class GameWorkspaceScreenViewModel : ObservableObject
{
    private readonly GameWorkspaceViewModel _core;
    private readonly Func<Task> _launchRequested;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<WorkspaceTargetViewModel> _targets = [];
    private IReadOnlyList<WorkspaceContentProfileViewModel> _contentProfiles = [];
    private IReadOnlyList<WorkspaceCheckpointViewModel> _checkpoints = [];
    private IReadOnlyList<WorkspaceContentUpdateViewModel> _contentUpdates = [];
    private IReadOnlyList<WorkspaceFactViewModel> _facts = [];
    private IReadOnlyList<DiagnosticRowViewModel> _previewDiagnostics = [];
    private ErrorViewModel? _gameError;
    private ErrorViewModel? _previewError;
    private ErrorViewModel? _deploymentError;
    private ErrorViewModel? _targetsError;
    private string? _gameId;
    private string _gameTitle = string.Empty;
    private string _gameSummary = string.Empty;
    private string _gameInstallState = string.Empty;
    private string _gameInstallTone = "neutral";
    private bool _gameReady;
    private bool _hasSelection;
    private bool _isLoadingGame;
    private bool _hasLoadedGame;
    private bool _hasLoadedWorkspace;
    private bool _isLoadingWorkspace;
    private string? _selectedTargetId;
    private string? _selectedInstanceId;
    private string _deploymentSummary = string.Empty;
    private bool _hasDeployment;
    private bool _isLoadingDeployment;
    private bool _hasLoadedDeployment;
    private string _previewPlanId = string.Empty;
    private string _previewPlanHash = string.Empty;
    private string _previewRequiredGrants = string.Empty;
    private bool _hasLaunchPreview;
    private bool _previewCanUse;
    private bool _isLaunchPreviewStale;
    private bool _isLoadingPreview;
    private bool _canLaunch;
    private string _previewSummary = string.Empty;

    /// <summary>Creates the workspace adapter over the Core workspace view model.</summary>
    public GameWorkspaceScreenViewModel(
        GameWorkspaceViewModel core,
        Func<Task> launchRequested,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(launchRequested);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _launchRequested = launchRequested;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        Basket = new CatalogBatch(this);
        Diagnostics = new InstanceDiagnosticsScreenViewModel(
            core.Diagnostics,
            requestRefresh,
            reportError,
            errorFactory);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        PreviewLaunchCommand = new AsyncRelayCommand(PreviewLaunchAsync);
        LaunchCommand = new AsyncRelayCommand(LaunchAsync);
        LoadMoreTargetsCommand = new AsyncRelayCommand(LoadMoreTargetsAsync);
        LoadMoreContentProfilesCommand = new AsyncRelayCommand(LoadMoreContentProfilesAsync);
        LoadMoreCheckpointsCommand = new AsyncRelayCommand(LoadMoreCheckpointsAsync);
        LoadMoreContentUpdatesCommand = new AsyncRelayCommand(LoadMoreContentUpdatesAsync);
        Refresh();
    }

    /// <summary>Game id.</summary>
    public string? GameId
    {
        get => _gameId;
        private set => SetProperty(ref _gameId, value);
    }

    /// <summary>Read-only instance diagnostics and bounded log adapter.</summary>
    public InstanceDiagnosticsScreenViewModel Diagnostics { get; }

    /// <summary>Whether a game is selected.</summary>
    public bool HasSelection
    {
        get => _hasSelection;
        private set => SetProperty(ref _hasSelection, value);
    }

    /// <summary>Game display title.</summary>
    public string GameTitle
    {
        get => _gameTitle;
        private set => SetProperty(ref _gameTitle, value);
    }

    /// <summary>Game summary.</summary>
    public string GameSummary
    {
        get => _gameSummary;
        private set => SetProperty(ref _gameSummary, value);
    }

    /// <summary>Install state token.</summary>
    public string GameInstallState
    {
        get => _gameInstallState;
        private set => SetProperty(ref _gameInstallState, value);
    }

    /// <summary>Install state tone token.</summary>
    public string GameInstallTone
    {
        get => _gameInstallTone;
        private set => SetProperty(ref _gameInstallTone, value);
    }

    /// <summary>Whether the game reports ready.</summary>
    public bool GameReady
    {
        get => _gameReady;
        private set => SetProperty(ref _gameReady, value);
    }

    /// <summary>Game card error.</summary>
    public ErrorViewModel? GameError
    {
        get => _gameError;
        private set
        {
            if (SetProperty(ref _gameError, value))
                OnPropertyChanged(nameof(HasGameError));
        }
    }

    /// <summary>Whether a game card error is present.</summary>
    public bool HasGameError => GameError is not null;

    /// <summary>Whether a game card load is in flight.</summary>
    public bool IsLoadingGame
    {
        get => _isLoadingGame;
        private set => SetProperty(ref _isLoadingGame, value);
    }

    /// <summary>Whether a game card has loaded.</summary>
    public bool HasLoadedGame
    {
        get => _hasLoadedGame;
        private set => SetProperty(ref _hasLoadedGame, value);
    }

    /// <summary>Whether the workspace completed a load cycle.</summary>
    public bool HasLoadedWorkspace
    {
        get => _hasLoadedWorkspace;
        private set => SetProperty(ref _hasLoadedWorkspace, value);
    }

    /// <summary>Whether any workspace section is loading.</summary>
    public bool IsLoadingWorkspace
    {
        get => _isLoadingWorkspace;
        private set => SetProperty(ref _isLoadingWorkspace, value);
    }

    /// <summary>Selected target id.</summary>
    public string? SelectedTargetId
    {
        get => _selectedTargetId;
        private set => SetProperty(ref _selectedTargetId, value);
    }

    /// <summary>Selected instance id.</summary>
    public string? SelectedInstanceId
    {
        get => _selectedInstanceId;
        private set => SetProperty(ref _selectedInstanceId, value);
    }

    /// <summary>Targets list.</summary>
    public IReadOnlyList<WorkspaceTargetViewModel> Targets
    {
        get => _targets;
        private set => SetProperty(ref _targets, value);
    }

    /// <summary>Content profiles list.</summary>
    public IReadOnlyList<WorkspaceContentProfileViewModel> ContentProfiles
    {
        get => _contentProfiles;
        private set => SetProperty(ref _contentProfiles, value);
    }

    /// <summary>Checkpoints list.</summary>
    public IReadOnlyList<WorkspaceCheckpointViewModel> Checkpoints
    {
        get => _checkpoints;
        private set => SetProperty(ref _checkpoints, value);
    }

    /// <summary>Content updates list.</summary>
    public IReadOnlyList<WorkspaceContentUpdateViewModel> ContentUpdates
    {
        get => _contentUpdates;
        private set => SetProperty(ref _contentUpdates, value);
    }

    /// <summary>Game facts.</summary>
    public IReadOnlyList<WorkspaceFactViewModel> Facts
    {
        get => _facts;
        private set => SetProperty(ref _facts, value);
    }

    /// <summary>Deployment summary text.</summary>
    public string DeploymentSummary
    {
        get => _deploymentSummary;
        private set => SetProperty(ref _deploymentSummary, value);
    }

    /// <summary>Whether deployment state is available.</summary>
    public bool HasDeployment
    {
        get => _hasDeployment;
        private set => SetProperty(ref _hasDeployment, value);
    }

    /// <summary>Deployment error.</summary>
    public ErrorViewModel? DeploymentError
    {
        get => _deploymentError;
        private set
        {
            if (SetProperty(ref _deploymentError, value))
                OnPropertyChanged(nameof(HasDeploymentError));
        }
    }

    /// <summary>Whether a deployment error is present.</summary>
    public bool HasDeploymentError => DeploymentError is not null;

    /// <summary>Whether deployment state is loading.</summary>
    public bool IsLoadingDeployment
    {
        get => _isLoadingDeployment;
        private set => SetProperty(ref _isLoadingDeployment, value);
    }

    /// <summary>Whether deployment state has loaded.</summary>
    public bool HasLoadedDeployment
    {
        get => _hasLoadedDeployment;
        private set => SetProperty(ref _hasLoadedDeployment, value);
    }

    /// <summary>Targets load error.</summary>
    public ErrorViewModel? TargetsError
    {
        get => _targetsError;
        private set
        {
            if (SetProperty(ref _targetsError, value))
                OnPropertyChanged(nameof(HasTargetsError));
        }
    }

    /// <summary>Whether a targets error is present.</summary>
    public bool HasTargetsError => TargetsError is not null;

    /// <summary>Whether targets have more pages.</summary>
    public bool TargetsHasMore => _core.TargetsHasMore;

    /// <summary>Whether content profiles have more pages.</summary>
    public bool ContentProfilesHasMore => _core.ContentProfilesHasMore;

    /// <summary>Whether checkpoints have more pages.</summary>
    public bool CheckpointsHasMore => _core.CheckpointsHasMore;

    /// <summary>Whether content updates have more pages.</summary>
    public bool ContentUpdatesHasMore => _core.ContentUpdatesHasMore;

    /// <summary>Launch preview plan id.</summary>
    public string PreviewPlanId
    {
        get => _previewPlanId;
        private set => SetProperty(ref _previewPlanId, value);
    }

    /// <summary>Launch preview plan hash.</summary>
    public string PreviewPlanHash
    {
        get => _previewPlanHash;
        private set => SetProperty(ref _previewPlanHash, value);
    }

    /// <summary>Required grants text for preview.</summary>
    public string PreviewRequiredGrants
    {
        get => _previewRequiredGrants;
        private set => SetProperty(ref _previewRequiredGrants, value);
    }

    /// <summary>Whether a launch preview is present.</summary>
    public bool HasLaunchPreview
    {
        get => _hasLaunchPreview;
        private set => SetProperty(ref _hasLaunchPreview, value);
    }

    /// <summary>Whether the current preview may be used.</summary>
    public bool CanUseLaunchPreview
    {
        get => _previewCanUse;
        private set => SetProperty(ref _previewCanUse, value);
    }

    /// <summary>Whether the preview is stale.</summary>
    public bool IsLaunchPreviewStale
    {
        get => _isLaunchPreviewStale;
        private set => SetProperty(ref _isLaunchPreviewStale, value);
    }

    /// <summary>Whether preview loading is in flight.</summary>
    public bool IsLoadingPreview
    {
        get => _isLoadingPreview;
        private set => SetProperty(ref _isLoadingPreview, value);
    }

    /// <summary>Preview error.</summary>
    public ErrorViewModel? PreviewError
    {
        get => _previewError;
        private set
        {
            if (SetProperty(ref _previewError, value))
                OnPropertyChanged(nameof(HasPreviewError));
        }
    }

    /// <summary>Whether a preview error is present.</summary>
    public bool HasPreviewError => PreviewError is not null;

    /// <summary>Preview diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> PreviewDiagnostics
    {
        get => _previewDiagnostics;
        private set => SetProperty(ref _previewDiagnostics, value);
    }

    /// <summary>Whether a launch command is available.</summary>
    public bool CanLaunch
    {
        get => _canLaunch;
        private set
        {
            if (SetProperty(ref _canLaunch, value))
                LaunchCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Human-readable preview summary.</summary>
    public string PreviewSummary
    {
        get => _previewSummary;
        private set => SetProperty(ref _previewSummary, value);
    }

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Preview command.</summary>
    public AsyncRelayCommand PreviewLaunchCommand { get; }

    /// <summary>Launch command; opens the plan/consent dialog through the shell adapter.</summary>
    public AsyncRelayCommand LaunchCommand { get; }

    /// <summary>Load more targets command.</summary>
    public AsyncRelayCommand LoadMoreTargetsCommand { get; }

    /// <summary>Load more content profiles command.</summary>
    public AsyncRelayCommand LoadMoreContentProfilesCommand { get; }

    /// <summary>Load more checkpoints command.</summary>
    public AsyncRelayCommand LoadMoreCheckpointsCommand { get; }

    /// <summary>Load more content updates command.</summary>
    public AsyncRelayCommand LoadMoreContentUpdatesCommand { get; }

    /// <summary>Refreshes the workspace.</summary>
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

    /// <summary>Requests a read-only launch preview.</summary>
    public async Task PreviewLaunchAsync()
    {
        try
        {
            await _core.PreviewLaunchAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Starts the launch plan/consent flow through the shell adapter.</summary>
    public async Task LaunchAsync()
    {
        try
        {
            await _launchRequested().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Loads more targets.</summary>
    public Task LoadMoreTargetsAsync() => LoadMoreAsync(_core.LoadMoreTargetsAsync);

    /// <summary>Loads more content profiles.</summary>
    public Task LoadMoreContentProfilesAsync() => LoadMoreAsync(_core.LoadMoreContentProfilesAsync);

    /// <summary>Loads more checkpoints.</summary>
    public Task LoadMoreCheckpointsAsync() => LoadMoreAsync(_core.LoadMoreCheckpointsAsync);

    /// <summary>Loads more content updates.</summary>
    public Task LoadMoreContentUpdatesAsync() => LoadMoreAsync(_core.LoadMoreContentUpdatesAsync);

    /// <summary>Selects a target; selection only changes input for preview/launch.</summary>
    public void SelectTarget(string targetId)
    {
        _core.SelectTarget(targetId);
        _requestRefresh();
    }

    /// <summary>Selects a content instance and loads its deployment state.</summary>
    public async Task SelectInstanceAsync(string instanceId)
    {
        try
        {
            await _core.SelectInstanceAsync(instanceId).ConfigureAwait(true);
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
        GameId = _core.GameId;
        var game = Card;
        HasSelection = _core.HasSelection;
        GameTitle = game?.DisplayName ?? _core.GameId ?? string.Empty;
        GameSummary = game?.Summary ?? string.Empty;
        GameInstallState = game?.InstallState ?? string.Empty;
        GameInstallTone = Presentation.Tone(StatusPresentation.FromInstallState(game?.InstallState));
        GameReady = game?.Ready ?? false;
        GameError = _errorFactory(_core.GameError);
        IsLoadingGame = _core.IsLoadingGame;
        HasLoadedGame = _core.HasLoadedGame;
        HasLoadedWorkspace = _core.HasLoadedWorkspace;
        IsLoadingWorkspace = _core.IsLoadingWorkspace;
        SelectedTargetId = _core.SelectedTargetId;
        SelectedInstanceId = _core.SelectedInstanceId;
        Facts = game?.Facts
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new WorkspaceFactViewModel(pair.Key, pair.Value))
            .ToArray()
            ?? [];
        var layout = game?.Capabilities?.Workspace;
        var targets = GameWorkspaceComposer.Shelf(layout, _core.Targets);
        if (targets.Count != Targets.Count || targets.Where((target, i) =>
                !ReferenceEquals(target, Targets[i].Target) || !ReferenceEquals(layout, Targets[i].Layout)).Any())
            Targets = targets.Select(target =>
                new WorkspaceTargetViewModel(target, target.Id == SelectedTargetId, SelectTarget, layout)).ToArray();
        else
            foreach (var target in Targets)
                target.IsSelected = target.Id == SelectedTargetId;
        SelectedTarget = Targets.FirstOrDefault(t => t.IsSelected);
        var profiles = _core.ContentProfiles;
        if (profiles.Count != ContentProfiles.Count || profiles.Where((profile, i) =>
                !ReferenceEquals(profile, ContentProfiles[i].Profile)
                || ContentProfiles[i].IsSelected != (profile.InstanceId == SelectedInstanceId)).Any())
            ContentProfiles = profiles.Select(profile => new WorkspaceContentProfileViewModel(
                profile, profile.InstanceId == SelectedInstanceId, SelectInstanceAsync)).ToArray();
        // Never show or edit a different profile while the target's content page is loading.
        SelectedProfile = layout is not null && SelectedTargetId != SelectedInstanceId
            || ProfileMods && SelectedTarget?.Target.Kind != GameTargetKind.Profile
            ? null : ContentProfiles.FirstOrDefault(p => p.IsSelected);
        SyncCatalogContext();
        RefreshContent();
        Checkpoints = _core.Checkpoints
            .Where(checkpoint => checkpoint.GameId == GameId && checkpoint.TargetId == SelectedTargetId)
            .Select(checkpoint => new WorkspaceCheckpointViewModel(checkpoint))
            .ToArray();
        ContentUpdates = _core.ContentUpdates
            .Where(update => !HasProfiles || string.IsNullOrEmpty(update.InstanceId) || update.InstanceId == SelectedInstanceId)
            .Select(update => new WorkspaceContentUpdateViewModel(update))
            .ToArray();
        TargetsError = _errorFactory(_core.TargetsError);
        CheckpointError = _core.CheckpointsError?.Code == ApiErrorCodes.CapabilityUnavailable
            ? null : _errorFactory(_core.CheckpointsError);
        ContentError = _errorFactory(_core.IsContentProfilesUnavailable ? null : _core.ContentProfilesError)
            ?? _errorFactory(_core.IsContentUpdatesUnavailable ? null : _core.ContentUpdatesError);
        var deployment = _core.DeploymentState;
        HasDeployment = deployment is not null;
        DeploymentSummary = deployment is null || (deployment.Files.Count == 0 && deployment.Warnings.Count == 0)
            ? string.Empty
            : string.Join("  ·  ", new[] { deployment.Method, $"{deployment.Files.Count} files",
                deployment.Warnings.Count == 0 ? null : $"{deployment.Warnings.Count} warnings" }
                .Where(value => !string.IsNullOrEmpty(value)));
        DeploymentError = _core.IsDeploymentUnavailable ? null : _errorFactory(_core.DeploymentError);
        IsLoadingDeployment = _core.IsLoadingDeployment;
        HasLoadedDeployment = _core.HasLoadedDeployment;
        var preview = _core.LaunchPreview;
        HasLaunchPreview = preview is not null;
        PreviewPlanId = preview?.PlanId ?? string.Empty;
        PreviewPlanHash = preview?.PlanHash ?? string.Empty;
        PreviewRequiredGrants = preview is null
            ? string.Empty
            : string.Join(", ", preview.RequiredGrants.Select(kind => kind.ToString().ToLowerInvariant()));
        PreviewSummary = preview is null
            ? string.Empty
            : $"{preview.SubjectKind} {preview.SubjectId} via {preview.SourcePlugin}";
        PreviewDiagnostics = preview?.Diagnostics
            .Select(item => new DiagnosticRowViewModel(ErrorPresenter.PresentDiagnostic(item)))
            .ToArray()
            ?? [];
        PreviewError = _errorFactory(_core.PreviewError);
        IsLoadingPreview = _core.IsLoadingPreview;
        IsLaunchPreviewStale = _core.IsLaunchPreviewStale;
        CanUseLaunchPreview = _core.CanUseLaunchPreview;
        CanLaunch = _core.DefaultLaunchCommand is not null;
        Diagnostics.Refresh();
        OnAllPropertiesChanged();
        LoadMoreTargetsCommand.RaiseCanExecuteChanged();
        LoadMoreContentProfilesCommand.RaiseCanExecuteChanged();
        LoadMoreCheckpointsCommand.RaiseCanExecuteChanged();
        LoadMoreContentUpdatesCommand.RaiseCanExecuteChanged();
    }

    private async Task LoadMoreAsync(Func<CancellationToken, Task> load)
    {
        try
        {
            await load(CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }
}
