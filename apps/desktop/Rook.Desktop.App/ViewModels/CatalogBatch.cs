using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;

namespace Rook.Desktop.App.ViewModels;

public sealed class CatalogChoice(ContentPackage package) : ObservableObject
{
    public ContentPackage Package => package;
    public ContentPresentation Presentation { get; } = ContentPresentation.From(package.Facts, package.Version, null);
    public bool Installed { get; init; }
    private bool _chosen;
    public bool Chosen { get => _chosen; internal set => SetProperty(ref _chosen, value); }
}

/// <summary>One editable selection per game, instance and content category. Searching and
/// paging do not own it. Only the exact, still-current resolution can start an install.</summary>
public sealed class CatalogBatch : ObservableObject
{
    private readonly GameWorkspaceScreenViewModel _workspace;
    private PlannedActionViewModel<ContentPlanView, ContentApplyOutcome>? _resolution;
    private CancellationTokenSource? _pending;
    private bool _applying;
    private bool _checking;
    private string? _gameId;
    private string? _instanceId;
    private string? _kind;

    internal CatalogBatch(GameWorkspaceScreenViewModel workspace) => _workspace = workspace;

    public IReadOnlyList<ContentPackage> Picks { get; private set; } = [];
    public IReadOnlyList<ContentPackage> Additional { get; private set; } = [];
    public IReadOnlyList<string> Notices { get; private set; } = [];
    public bool HasPicks => Picks.Count != 0;
    public bool Editing => !_applying;
    public bool CanInstall => HasPicks && !_checking && !_applying && !Blocked && !InstallBusy;
    public bool InstallBusy { get; private set; }

    internal void SetInstallBusy(bool busy)
    {
        if (InstallBusy == busy) return;
        InstallBusy = busy;
        // A completed import or install invalidates the resolved selection. Keep the
        // user's choices, but don't apply an outdated result or queue a second write.
        if (!busy && HasPicks && !_applying) Replace(Picks);
        else OnAllPropertiesChanged();
    }
    public bool Blocked { get; private set; }
    public bool CanRetry { get; private set; }
    public ContentPackage? Alternative { get; private set; }
    public string AlternativeLabel => $"Remove {Alternative?.Name}";
    public string ConflictHint => Alternative is not null ? "The rest work together without this item."
        : Picks.Count > 1 ? "Remove an item to check the rest together." : "Choose another result or change the profile.";
    public string Heading => $"Selected · {Picks.Count}";
    public string Destination { get; private set; } = string.Empty;
    public string InstallLabel => _checking ? "Checking compatibility…" : _applying ? "Installing…"
        : InstallBusy ? "Another install is in progress"
        : CanRetry ? "Check again" : $"Install {Picks.Count + Additional.Count}";

    internal bool Contains(ContentPackage package) => Picks.Any(p => p.Id == package.Id);

    internal void Pick(ContentPackage package, bool installNow = false)
    {
        var actions = _workspace.Actions;
        if (_applying || string.IsNullOrWhiteSpace(package.Id) || actions is null
            || !actions.TryGetSelectedContentProfile(out var game, out var profile)
            || !_workspace.IsCurrentCatalogSelection(game, profile.InstanceId, package)
            || _workspace.AlreadyInstalled(package)) return;
        if (HasPicks && (_gameId != game || _instanceId != profile.InstanceId || _kind != package.Kind)) Reset();
        if (Contains(package) || installNow && HasPicks) return;
        _gameId = game;
        _instanceId = profile.InstanceId;
        _kind = package.Kind;
        Destination = profile.DisplayName;
        Replace([.. Picks, package], installNow);
    }

    internal void Remove(ContentPackage package)
    {
        if (_applying || !Contains(package)) return;
        Replace(Picks.Where(p => p.Id != package.Id).ToArray());
    }

    internal void Reset()
    {
        if (!HasPicks) return;
        _applying = false;
        Replace([]);
    }

    private void Replace(IReadOnlyList<ContentPackage> items, bool installNow = false)
    {
        _pending?.Cancel();
        _pending = null;
        _resolution?.Dispose();
        _resolution = null;
        Picks = items;
        Additional = [];
        Notices = [];
        Alternative = null;
        CanRetry = Blocked = false;
        _checking = HasPicks;
        foreach (var choice in _workspace.CatalogCards) choice.Chosen = Contains(choice.Package);
        OnAllPropertiesChanged();
        if (!HasPicks) return;
        _pending = new CancellationTokenSource();
        _ = ResolveAsync(_pending, installNow);
    }

    private bool Current() => _gameId is not null && _instanceId is not null
        && _workspace.Actions.IsCurrentContentProfile(_gameId, _instanceId);

    private async Task ResolveAsync(CancellationTokenSource request, bool installNow)
    {
        using (request)
        {
            try
            {
                // Coalesce quick additions without slowing down a single Install click.
                if (!installNow) await Task.Delay(250, request.Token);
                if (request != _pending) return;
                if (!Current()) { Reset(); return; }
                var selections = Picks.Select(item => new ContentSelection(item.Id, item.Version)).ToArray();
                var action = _workspace.Actions.ResolveInstall(new ContentPlanCommand(_instanceId!, selections, _gameId));
                _resolution = action;
                await action.PlanAsync(request.Token);
                if (request != _pending) return;
                if (!Current()) { Reset(); return; }
                var plan = action.Plan;
                if (plan is null || action.IsStale || plan.GameId != _gameId || plan.InstanceId != _instanceId)
                {
                    CanRetry = true;
                    Notices = [plan is null && action.Error is { } error ? error.Message : "The profile changed. Check this selection again."];
                }
                else
                {
                    var existing = new HashSet<string>(Picks.Select(p => p.Id), StringComparer.Ordinal);
                    foreach (var entry in _workspace.SelectedProfile!.Profile.Entries)
                    {
                        existing.Add(entry.Id);
                        if (entry.Facts.TryGetValue("catalogId", out var id)) existing.Add(id);
                    }
                    Additional = plan.Packages.Where(p => existing.Add(p.Id)).ToArray();
                    Blocked = !action.CanApply || plan.Conflicts.Count != 0;
                    Notices = plan.Conflicts.Select(c => c.Message).Concat(plan.Warnings).Distinct().ToArray();
                    if (Blocked && Notices.Count == 0)
                        Notices = [plan.Diagnostics.FirstOrDefault()?.Message ?? "These items can't be installed together."];
                    if (Blocked && Picks.Count > 1 && plan.Conflicts.Count > 0)
                    {
                        // One bounded, read-only probe. Never assume a transitive conflict
                        // identifies a root, and never silently drop a user's choice.
                        var candidate = Picks.LastOrDefault(p => plan.Conflicts.Any(c => c.PackageId == p.Id)) ?? Picks[^1];
                        var rest = selections.Where(s => s.PackageId != candidate.Id).ToArray();
                        using var probe = _workspace.Actions.ResolveInstall(new ContentPlanCommand(_instanceId!, rest, _gameId));
                        await probe.PlanAsync(request.Token);
                        if (request != _pending) return;
                        if (!Current()) { Reset(); return; }
                        if (probe.CanApply && probe.Plan is { Conflicts.Count: 0 } alternative
                            && alternative.InstanceId == _instanceId && alternative.GameId == _gameId)
                            Alternative = candidate;
                    }
                }
                _pending = null;
                _checking = false;
                OnAllPropertiesChanged();
                if (installNow && CanInstall && Notices.Count == 0) Install();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        }
    }

    internal void Install()
    {
        if (!CanInstall || !Current()) return;
        if (CanRetry || _resolution is not { CanApply: true } action)
        {
            Replace(Picks);
            return;
        }
        var captured = Picks;
        _resolution = null; // Ownership passes to the dialog, including cancellation.
        _applying = true;
        OnAllPropertiesChanged();
        void Finished(bool success)
        {
            if (!ReferenceEquals(Picks, captured)) return;
            if (success) Reset();
            else
            {
                _applying = false;
                CanRetry = true;
                OnAllPropertiesChanged();
            }
        }
        _workspace.Actions.StartInstall(action, captured.Count == 1 ? captured[0].Name : $"{captured.Count} items",
            () => ReferenceEquals(Picks, captured) && Current(), Finished);
    }
}
