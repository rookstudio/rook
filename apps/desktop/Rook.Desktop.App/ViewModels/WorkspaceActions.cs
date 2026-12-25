using Re.Application;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Threading;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

public sealed partial class GameWorkspaceScreenViewModel
{
    /// <summary>Consent-gated target, checkpoint and content mutations for the selected game.</summary>
    public WorkspaceActions Actions { get; internal set; } = null!;
}

/// <summary>Revalidates the selected game, target and entries before starting each user
/// action. Refreshes only the game it started for while that game is still shown.</summary>
public sealed class WorkspaceActions
{
    private readonly GameWorkspaceScreenViewModel _workspace;
    private readonly ShellViewModel _shell;
    private readonly UiThreadGate _gate;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private readonly Func<ConsentDialogViewModel, bool> _showConsentDialog;
    private readonly Action _scheduleRefresh;

    internal WorkspaceActions(
        GameWorkspaceScreenViewModel workspace,
        ShellViewModel shell,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        Func<ConsentDialogViewModel, bool> showConsentDialog,
        Action scheduleRefresh)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(errorFactory);
        ArgumentNullException.ThrowIfNull(showConsentDialog);
        ArgumentNullException.ThrowIfNull(scheduleRefresh);
        _workspace = workspace;
        _shell = shell;
        _gate = gate;
        _errorFactory = errorFactory;
        _showConsentDialog = showConsentDialog;
        _scheduleRefresh = scheduleRefresh;
    }

    /// <summary>Starts the plan-first persistent activation for one target. Local selection stays
    /// a workspace-only choice; activation through this method changes the game's active target
    /// only after explicit consent.</summary>
    public void Activate(WorkspaceTargetViewModel target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _gate.Post(() => ActivateOnUi(target));
    }

    internal void Manage(GameTarget target, string? action, string? name = null) => _gate.Post(() =>
    {
        bool Current() => !_shell.GameWorkspace.IsTargetSnapshotStale && TryCurrentGame(out var gameId)
            && gameId == target.GameId && FindTarget(gameId, target.Id) is { } current
            && current.Name == target.Name && current.Kind == target.Kind
            && (!_workspace.IsStarting && _workspace.Card?.Stats?.Running != true || !current.Rules.RequiresClosedGame)
            && (action is null ? current.Rules.CanDelete : current.HasCapability(action));
        if (!Current()) return;
        var verb = action switch
        {
            GameTargetCapabilities.Rename => "Rename",
            GameTargetCapabilities.Duplicate => "Duplicate",
            null => "Delete",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        var operation = action is null
            ? _shell.GameActions.CreateTargetDelete(target.GameId, target.Id)
            : _shell.GameActions.CreateTargetCreate(target.GameId, name!, target.Kind, source: new(target.Id, action));
        var description = action is null
            ? $"Delete “{target.Name}” and its local files? This cannot be undone."
            : $"{verb} “{target.Name}” as “{name}”.";
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(operation, _gate, _errorFactory,
            title: $"{verb} {_workspace.TargetNoun}", description: description);
        if (action is null) dialog.UseSimpleConfirmation(verb, description);
        else dialog.UseDirectAction(verb, EffectKind.Write);
        dialog.StillCurrent = Current;
        void AfterDelete(bool succeeded)
        {
            if (!succeeded || !IsShowingGame(target.GameId) || _shell.GameWorkspace.SelectedTargetId != target.Id)
                return;
            var remaining = _workspace.Targets.Where(item => item.Id != target.Id);
            var next = remaining.FirstOrDefault(item => item.Target.Active) ?? remaining.FirstOrDefault();
            _shell.GameWorkspace.SelectTarget(next?.Id);
        }
        ShowOperationDialog(dialog, target.GameId, action is null ? AfterDelete : null, selectCreated: action is not null);
    });

    internal void Import(string gameId, string name, string path) => _gate.Post(() =>
    {
        if (_shell.GameWorkspace.IsTargetSnapshotStale || !TryCurrentGame(out var current)
            || current != gameId || !TryCreatableKind(gameId, out var kind)
            || _workspace.Layout?.Import is not { } format || string.IsNullOrWhiteSpace(name)
            || !Path.IsPathFullyQualified(path)
            || !format.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return;
        var action = _shell.GameActions.CreateTargetCreate(gameId, name.Trim(), kind, null, path, format.Downloads);
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(action, _gate, _errorFactory,
            title: $"Import {name.Trim()}", description: $"Create a new {_workspace.TargetNoun} from {Path.GetFileName(path)}.");
        dialog.UseDirectAction("Import", format.Downloads ? [EffectKind.Write, EffectKind.Network] : [EffectKind.Write]);
        dialog.StillCurrent = () => IsShowingGame(gameId);
        ShowOperationDialog(dialog, gameId, selectCreated: true);
    });
    /// <summary>Creates one target of the kind the current game advertises as creatable.</summary>
    public void Create(string name) => CreateBuild(name, null);

    /// <summary>Creates one target using options that must match the game's declared creation
    /// fields. Values are revalidated before the consent dialog is built.</summary>
    internal void CreateBuild(string name, IReadOnlyDictionary<string, string>? values) =>
        _gate.Post(() => CreateOnUi(name, values));

    /// <summary>Creates a checkpoint of the selected backup-capable target.</summary>
    public void Checkpoint(string reason) =>
        _gate.Post(() => CheckpointOnUi(reason));

    /// <summary>Restores one current checkpoint of this game.</summary>
    public void Restore(WorkspaceCheckpointViewModel checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        _gate.Post(() => RestoreOnUi(checkpoint));
    }

    /// <summary>Toggles one current entry of the selected profile.</summary>
    public void Toggle(WorkspaceContentEntryViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _gate.Post(() => ToggleOnUi(entry));
    }

    /// <summary>Enables or disables exact current entries of the selected profile in one write.
    /// Entries must come from the currently selected game and profile, be editable, and have no
    /// duplicate ids; stale, read-only, readonly-profile or unsupported requests are refused
    /// without opening consent.</summary>
    public void SetEnabled(IReadOnlyList<WorkspaceContentEntryViewModel> entries, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var captured = entries.ToArray();
        _gate.Post(() => SetEnabledOnUi(captured, enabled));
    }

    /// <summary>Moves one active ordered entry within the selected profile's active order.</summary>
    public void Move(WorkspaceContentEntryViewModel entry, int delta)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _gate.Post(() => MoveOnUi(entry, delta));
    }

    /// <summary>Moves one active ordered entry to the zero-based position in the selected
    /// profile's complete active order. The write always contains every active entry id in the
    /// resulting order; inactive, stale, unsupported and out-of-range requests are refused.</summary>
    public void MoveTo(WorkspaceContentEntryViewModel entry, int position)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _gate.Post(() => MoveToOnUi(entry, position));
    }

    /// <summary>Checks the selected profile for updates.</summary>
    public void CheckUpdates() => _gate.Post(CheckUpdatesOnUi);

    /// <summary>Applies updates to the selected profile.</summary>
    public void ApplyUpdates() => _gate.Post(ApplyUpdatesOnUi);

    /// <summary>Deploys pending changes to the active profile.</summary>
    internal void ApplyDeployment() => _gate.Post(ApplyDeploymentOnUi);

    /// <summary>Asks the selected profile's game to compute and write its active order.</summary>
    public void Sort() => _gate.Post(SortOnUi);

    internal PlannedActionViewModel<ContentPlanView, ContentApplyOutcome> ResolveInstall(ContentPlanCommand command) =>
        _shell.ContentActions.CreateApplyContent(command);

    /// <summary>The client used for read-only content browsing through this workspace's shell.</summary>
    internal IApplicationApi Api => _shell.Session.Api;

    /// <summary>Whether this action surface's UI gate was disposed.</summary>
    internal bool IsDisposed => _gate.IsDisposed;

    /// <summary>Posts one projection update to the workspace UI thread.</summary>
    internal void PostUi(Action action) => _gate.Post(action);

    /// <summary>Re-reads the exact selected game and profile for a catalog request.</summary>
    internal bool TryGetSelectedContentProfile(out string gameId, out ContentProfile profile) =>
        TrySelectedProfile(out gameId, out profile);

    /// <summary>Whether the exact game and profile captured by a catalog search are still selected
    /// and shown by the workspace.</summary>
    internal bool IsCurrentContentProfile(string gameId, string instanceId)
    {
        if (_gate.IsDisposed)
            return false;
        return TrySelectedProfile(out var currentGame, out var profile)
            && string.Equals(currentGame, gameId, StringComparison.Ordinal)
            && string.Equals(profile.InstanceId, instanceId, StringComparison.Ordinal);
    }

    private void ActivateOnUi(WorkspaceTargetViewModel target)
    {
        if (_shell.GameWorkspace.IsTargetSnapshotStale || !TryCurrentGame(out var gameId))
            return;
        if (!string.Equals(target.Target.GameId, gameId, StringComparison.Ordinal))
            return;
        var current = FindTarget(gameId, target.Id);
        if (current is null
            || !current.Rules.CanSelect
            || current.Active)
            return;
        var action = _shell.GameActions.CreateTargetSelect(gameId, current.Id);
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            _errorFactory,
            title: $"Activate {current.Name}",
            description: current.Kind == GameTargetKind.Profile
                ? $"Apply {current.Name} to the shared installation of {_workspace.GameTitle}."
                : $"Use {current.Name} by default, including outside Rook.");
        dialog.UseDirectAction("Activate", EffectKind.Write);
        dialog.StillCurrent = () => IsShowingGame(gameId) && FindTarget(gameId, current.Id)?.Rules.CanSelect == true;
        ShowOperationDialog(dialog, gameId);
    }

    private void CreateOnUi(string name, IReadOnlyDictionary<string, string>? values)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        var trimmed = name.Trim();
        if (!TryCurrentGame(out var gameId))
            return;
        if (!TryCreatableKind(gameId, out var kind))
            return;
        IReadOnlyList<GameCreationField> fields =
            _workspace.Card?.Capabilities?.Workspace?.CreateFields ?? [];
        if (!GameCreationOptions.TryResolve(fields, values, out var options))
            return;
        var action = _shell.GameActions.CreateTargetCreate(gameId, trimmed, kind, options);
        var noun = kind == GameTargetKind.Instance ? "an instance" : "a profile";
        var description = new List<string> { $"Add {noun} to {_workspace.GameTitle}" };
        if (options is not null)
        {
            foreach (var field in fields)
            {
                if (options.TryGetValue(field.Key, out var value))
                    description.Add($"{CreateFieldLabel(field)}: {CreateOptionLabel(field, value)}");
            }
        }
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(
            action,
            _gate,
            _errorFactory,
            title: $"Create {trimmed}",
            description: string.Join(" · ", description));
        dialog.UseDirectAction("Create", EffectKind.Write);
        dialog.StillCurrent = () => IsShowingGame(gameId);
        ShowOperationDialog(dialog, gameId, selectCreated: true);
    }

    private static string CreateFieldLabel(GameCreationField field) =>
        string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim();

    private static string CreateOptionLabel(GameCreationField field, string value) =>
        field.Choices is not null
        && field.Choices.TryGetValue(value, out var label)
        && !string.IsNullOrWhiteSpace(label)
            ? label.Trim()
            : value;

    internal void StartInstall(
        PlannedActionViewModel<ContentPlanView, ContentApplyOutcome> action,
        string name, Func<bool> current, Action<bool> finished)
    {
        var plan = action.Plan!;
        var dialog = ConsentDialogViewModel.ForPlanned(action, _gate, _errorFactory,
            title: $"Install {name}", description: $"Add to {plan.DisplayName ?? plan.InstanceId} with required dependencies.");
        dialog.UseDirectAction("Install", EffectKind.Write, EffectKind.Network);
        dialog.StillCurrent = current;
        var started = false;
        dialog.OperationStarted += _ => started = true;
        dialog.Closed += () => { if (!started) finished(false); };
        ShowOperationDialog(dialog, plan.GameId, finished);
    }

    private void CheckpointOnUi(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return;
        var trimmed = reason.Trim();
        if (!TryCurrentGame(out var gameId))
            return;
        var target = _shell.GameWorkspace.SelectedTarget;
        if (target is null
            || !string.Equals(target.GameId, gameId, StringComparison.Ordinal)
            || !target.HasCapability(GameTargetCapabilities.Backup))
            return;
        var action = _shell.GameActions.CreateCheckpointCreate(gameId, target.Id, trimmed);
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(
            action,
            _gate,
            _errorFactory,
            title: "Create checkpoint",
            description: $"Save a backup of {target.Name}.");
        dialog.UseDirectAction("Save checkpoint", EffectKind.Write);
        ShowOperationDialog(dialog, gameId);
    }

    private void RestoreOnUi(WorkspaceCheckpointViewModel checkpoint)
    {
        if (_shell.GameWorkspace.IsTargetSnapshotStale || !TryCurrentGame(out var gameId))
            return;
        var current = _shell.GameWorkspace.Checkpoints.FirstOrDefault(item =>
            string.Equals(item.Id, checkpoint.Id, StringComparison.Ordinal)
            && item.TargetId == _shell.GameWorkspace.SelectedTargetId
            && item.TargetId == checkpoint.TargetId
            && string.Equals(item.GameId, gameId, StringComparison.Ordinal));
        if (current is null)
            return;
        var action = _shell.GameActions.CreateCheckpointRestore(current.Id);
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(
            action,
            _gate,
            _errorFactory,
            title: "Restore checkpoint",
            description: $"Replace the current contents of {current.TargetName} with this backup.");
        ShowOperationDialog(dialog, gameId);
    }

    private void ToggleOnUi(WorkspaceContentEntryViewModel entry)
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (profile.Edit?.Enabled != true)
            return;
        if (!MatchesProfile(entry, gameId, profile))
            return;
        var current = FindEntry(profile, entry.Id);
        if (current is null)
            return;
        SetEnabledOnUi([entry], !current.Enabled);
    }

    private void SetEnabledOnUi(
        IReadOnlyList<WorkspaceContentEntryViewModel> entries,
        bool enabled)
    {
        if (entries.Count == 0)
            return;
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (profile.Edit?.Enabled != true)
            return;
        var ids = new string[entries.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var singleName = string.Empty;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id))
                return;
            if (!MatchesProfile(entry, gameId, profile))
                return;
            if (!seen.Add(entry.Id))
                return;
            var current = FindEntry(profile, entry.Id);
            if (current is null || IsReadonly(current) || !entry.CanToggle)
                return;
            ids[index] = entry.Id;
            if (entries.Count == 1)
                singleName = current.Name;
        }
        var action = _shell.ContentActions.CreateToggleContent(
            profile.InstanceId,
            ids,
            enabled,
            gameId);
        var verb = enabled ? "Enable" : "Disable";
        var subject = entries.Count == 1 ? singleName : $"{ids.Length} selected items";
        var dialog = ConsentDialogViewModel.ForSingleStepValue(
            action, _gate, _errorFactory,
            title: $"{verb} {subject}",
            description: $"Change the selection in {profile.DisplayName}.");
        dialog.UseDirectAction(verb, EffectKind.Write);
        ShowValueDialog(action, dialog, gameId);
    }

    private void MoveOnUi(WorkspaceContentEntryViewModel entry, int delta)
    {
        if (delta == 0)
            return;
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (profile.Edit?.Order != true)
            return;
        if (!MatchesProfile(entry, gameId, profile))
            return;
        var current = FindEntry(profile, entry.Id);
        if (current is null)
            return;
        var active = ActiveOrder(profile);
        if (active is null)
            return;
        var index = IndexOfEntry(active, current.Id);
        if (index < 0)
            return;
        var nextIndex = index + delta;
        if (nextIndex < 0 || nextIndex >= active.Count || nextIndex == index)
            return;
        SubmitMove(profile, current, active, index, nextIndex, delta < 0 ? "up" : "down", gameId);
    }

    private void MoveToOnUi(WorkspaceContentEntryViewModel entry, int position)
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (profile.Edit?.Order != true)
            return;
        if (!MatchesProfile(entry, gameId, profile))
            return;
        var current = FindEntry(profile, entry.Id);
        if (current is null)
            return;
        var active = ActiveOrder(profile);
        if (active is null)
            return;
        var index = IndexOfEntry(active, current.Id);
        if (index < 0 || position < 0 || position >= active.Count || position == index)
            return;
        SubmitMove(profile, current, active, index, position, position < index ? "up" : "down", gameId);
    }

    private void SubmitMove(
        ContentProfile profile,
        ContentEntry current,
        List<ContentEntry> active,
        int index,
        int position,
        string direction,
        string gameId)
    {
        var moved = active[index];
        active.RemoveAt(index);
        active.Insert(position, moved);
        if (active.Count < 2)
            return;
        var ids = active.Select(item => item.Id).ToArray();
        var action = _shell.ContentActions.CreateReorderContent(profile.InstanceId, ids, gameId);
        var dialog = ConsentDialogViewModel.ForSingleStepValue(
            action,
            _gate,
            _errorFactory,
            title: $"Move {current.Name} {direction}",
            description: $"{profile.DisplayName}  ·  Position {index + 1} → {position + 1} of {active.Count}");
        dialog.UseDirectAction("Move", EffectKind.Write);
        ShowValueDialog(action, dialog, gameId);
    }

    private static List<ContentEntry>? ActiveOrder(ContentProfile profile)
    {
        var active = new List<ContentEntry>(profile.Entries.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in profile.Entries)
        {
            if (!entry.Enabled)
                continue;
            // A supported ordered set must give every enabled entry a position; omitting one
            // would send an incomplete active order and drop it on the provider.
            if (entry.Order is null
                || string.IsNullOrWhiteSpace(entry.Id)
                || !ids.Add(entry.Id))
                return null;
            active.Add(entry);
        }
        return active.OrderBy(entry => entry.Order!.Value).ToList();
    }

    private static int IndexOfEntry(IReadOnlyList<ContentEntry> entries, string id)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            if (string.Equals(entries[index].Id, id, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private static bool MatchesProfile(
        WorkspaceContentEntryViewModel entry,
        string gameId,
        ContentProfile profile) =>
        string.Equals(entry.GameId, gameId, StringComparison.Ordinal)
        && string.Equals(entry.InstanceId, profile.InstanceId, StringComparison.Ordinal);

    private static bool IsReadonly(ContentEntry entry) =>
        string.Equals(
            entry.Facts.GetValueOrDefault("editable"),
            "false",
            StringComparison.OrdinalIgnoreCase);

    private void SortOnUi()
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (profile.Edit?.Sort != true)
            return;
        var action = _shell.ContentActions.CreateSortContent(profile.InstanceId, gameId);
        var dialog = ConsentDialogViewModel.ForSingleStepValue(
            action,
            _gate,
            _errorFactory,
            title: "Sort content",
            description: $"Reorder enabled items in {profile.DisplayName} using the game's sorting rules.");
        dialog.UseDirectAction("Sort", EffectKind.Write);
        ShowValueDialog(action, dialog, gameId);
    }

    private void CheckUpdatesOnUi()
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        var action = _shell.ContentActions.CreateCheckContentUpdate(
            new ContentUpdateCheckQuery(gameId, profile.InstanceId));
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            _errorFactory,
            title: "Check content updates",
            description: $"Look for new versions for {profile.DisplayName}.");
        dialog.UseDirectAction("Check for updates", EffectKind.Network, EffectKind.Write);
        dialog.StillCurrent = () => IsCurrentContentProfile(gameId, profile.InstanceId);
        ShowOperationDialog(dialog, gameId);
    }

    private void ApplyUpdatesOnUi()
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        var action = _shell.ContentActions.CreateApplyContentUpdate(
            new ContentUpdatePlanQuery(gameId, profile.InstanceId));
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            _errorFactory,
            title: "Apply content updates",
            description: $"Download and install updates for {profile.DisplayName}.");
        dialog.UseDirectAction("Update", EffectKind.Network, EffectKind.Write);
        dialog.StillCurrent = () => IsCurrentContentProfile(gameId, profile.InstanceId);
        ShowOperationDialog(dialog, gameId);
    }

    private void ApplyDeploymentOnUi()
    {
        if (!TrySelectedProfile(out var gameId, out var profile))
            return;
        if (!profile.IsActive || !profile.RequiresDeployment)
            return;
        var action = _shell.ContentActions.CreateApplyDeployment(
            new DeploymentQuery(profile.InstanceId, gameId));
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            _errorFactory,
            title: "Apply content changes",
            description: $"Update the game files to match {profile.DisplayName}.");
        dialog.UseDirectAction("Apply changes", EffectKind.Write);
        dialog.StillCurrent = () => IsCurrentContentProfile(gameId, profile.InstanceId);
        ShowOperationDialog(dialog, gameId);
    }

    private bool TryCurrentGame(out string gameId)
    {
        gameId = string.Empty;
        var current = _shell.GameWorkspace.GameId;
        if (string.IsNullOrEmpty(current))
            return false;
        if (!string.Equals(_workspace.GameId, current, StringComparison.Ordinal))
            return false;
        if (!IsShowingGame(current))
            return false;
        gameId = current;
        return true;
    }

    private bool IsShowingGame(string gameId) => _shell.CurrentRoute switch
    {
        GameRoute route => string.Equals(route.GameId, gameId, StringComparison.Ordinal),
        GameContentRoute route => string.Equals(route.GameId, gameId, StringComparison.Ordinal),
        _ => false,
    };

    private bool TrySelectedProfile(out string gameId, out ContentProfile profile)
    {
        gameId = string.Empty;
        profile = null!;
        if (_shell.GameWorkspace.IsContentSnapshotStale || !TryCurrentGame(out var currentGame))
            return false;
        var instanceId = _shell.GameWorkspace.SelectedInstanceId;
        if (string.IsNullOrEmpty(instanceId))
            return false;
        if (!string.Equals(_workspace.SelectedProfile?.InstanceId, instanceId, StringComparison.Ordinal))
            return false;
        var current = _shell.GameWorkspace.ContentProfiles.FirstOrDefault(item =>
            string.Equals(item.GameId, currentGame, StringComparison.Ordinal)
            && string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal));
        if (current is null)
            return false;
        gameId = currentGame;
        profile = current;
        return true;
    }

    private bool TryCreatableKind(string gameId, out GameTargetKind kind)
    {
        kind = default;
        var targets = _shell.GameWorkspace.Targets;
        var selectedId = _shell.GameWorkspace.SelectedTargetId;
        GameTarget? match = null;
        if (selectedId is not null)
        {
            match = targets.FirstOrDefault(target =>
                string.Equals(target.GameId, gameId, StringComparison.Ordinal)
                && string.Equals(target.Id, selectedId, StringComparison.Ordinal)
                && target.Rules.CanCreate);
        }
        match ??= targets.FirstOrDefault(target =>
            string.Equals(target.GameId, gameId, StringComparison.Ordinal)
            && target.Rules.CanCreate);
        if (match is null)
            return false;
        var capabilities = _workspace.Card?.Capabilities;
        if (capabilities?.Workspace is { } layout)
        {
            kind = layout.TargetKind;
            return true;
        }
        kind = match.Kind == GameTargetKind.Global
            ? capabilities?.ContributesInstances == true
                ? GameTargetKind.Instance
                : GameTargetKind.Profile
            : match.Kind;
        return true;
    }

    private GameTarget? FindTarget(string gameId, string targetId) =>
        _shell.GameWorkspace.Targets.FirstOrDefault(target =>
            string.Equals(target.GameId, gameId, StringComparison.Ordinal)
            && string.Equals(target.Id, targetId, StringComparison.Ordinal));

    private static ContentEntry? FindEntry(ContentProfile profile, string entryId) =>
        profile.Entries.FirstOrDefault(entry =>
            string.Equals(entry.Id, entryId, StringComparison.Ordinal));

    private void ShowOperationDialog(ConsentDialogViewModel dialog, string gameId, Action<bool>? finished = null,
        bool selectCreated = false)
    {
        var previous = _workspace.SelectedTargetId;
        void OnOperationStarted(OperationSession session)
        {
            dialog.OperationStarted -= OnOperationStarted;
            _ = ObserveRefreshAsync(session, gameId, finished, selectCreated, previous);
        }
        dialog.OperationStarted += OnOperationStarted;
        if (_showConsentDialog(dialog))
            return;
        dialog.OperationStarted -= OnOperationStarted;
        dialog.Dispose();
        finished?.Invoke(false);
    }

    private void ShowValueDialog<TResult>(
        SingleStepValueActionViewModel<TResult> action,
        ConsentDialogViewModel dialog,
        string gameId)
        where TResult : class
    {
        var handled = false;
        void OnChanged()
        {
            if (_gate.IsDisposed)
                return;
            if (!_gate.CheckAccess)
            {
                _gate.Post(OnChanged);
                return;
            }
            if (handled || action.IsDisposed || action.Phase != DesktopActionPhase.Succeeded)
                return;
            handled = true;
            action.Changed -= OnChanged;
            // An edit to one profile does not change the library's game-tab contributions.
            if (IsShowingGame(gameId)) _ = _workspace.RefreshAsync();
        }
        action.Changed += OnChanged;
        if (_showConsentDialog(dialog))
            return;
        action.Changed -= OnChanged;
        dialog.Dispose();
    }

    private async Task ObserveRefreshAsync(OperationSession session, string gameId, Action<bool>? finished,
        bool selectCreated, string? previous)
    {
        try
        {
            await session.WaitForTerminalAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (finished is not null) _gate.Post(() => finished(false));
            return;
        }
        if (_gate.IsDisposed)
            return;
        var success = session.Error is null && session.Status == OperationStatus.Succeeded;
        if (finished is not null) _gate.Post(() => finished(success));
        if (!success)
            return;
        var created = selectCreated ? (session.TypedOutcome as OperationOutcome<GameTarget>)?.Value : null;
        await RefreshCapturedGameAsync(gameId, created?.GameId == gameId ? created.Id : null, previous).ConfigureAwait(false);
    }

    internal async Task RefreshCapturedGameAsync(string gameId, string? created = null, string? previous = null)
    {
        if (_gate.IsDisposed)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() => _ = RefreshCapturedGameAsync(gameId, created, previous));
            return;
        }
        if (!string.Equals(_shell.GameWorkspace.GameId, gameId, StringComparison.Ordinal))
            return;
        if (!IsShowingGame(gameId))
            return;
        try
        {
            await _workspace.RefreshAsync().ConfigureAwait(true);
            // Follow the new instance locally, but never activate it or undo a newer selection.
            if (created is not null)
            {
                bool Follow() => !_gate.IsDisposed && IsShowingGame(gameId) && !_workspace.BrowsingCatalog
                    && _shell.GameWorkspace.SelectedTargetId == previous;
                while (Follow() && FindTarget(gameId, created) is null && _workspace.TargetsHasMore)
                {
                    var count = _shell.GameWorkspace.Targets.Count;
                    await _workspace.LoadMoreTargetsAsync().ConfigureAwait(true);
                    if (_shell.GameWorkspace.Targets.Count <= count) break;
                }
                if (Follow() && FindTarget(gameId, created) is not null) _workspace.SelectTarget(created);
            }
            // Game tabs (including settings forms) come from the library surface snapshot,
            // not the workspace's target and content feeds.
            if (!_gate.IsDisposed && IsShowingGame(gameId))
                await _shell.Library.RefreshGamesAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _shell.ShowError(exception);
            _scheduleRefresh();
        }
    }
}
