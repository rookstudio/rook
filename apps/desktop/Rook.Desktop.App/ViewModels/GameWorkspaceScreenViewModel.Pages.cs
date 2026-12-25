using System.Windows.Input;
using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.Core.GameWorkspace;

namespace Rook.Desktop.App.ViewModels;

public sealed record GameDestination(string Key, string Title, string Detail, GlyphKind Icon, ICommand OpenCommand);

public sealed partial class GameWorkspaceScreenViewModel
{
    private bool _isStarting;
    private LibraryRowViewModel? _libraryGame;
    private string _page = string.Empty;
    private IReadOnlyList<GameDestination> _extensions = [];

    public LibraryRowViewModel? LibraryGame
    {
        get => _libraryGame;
        internal set
        {
            if (!SetProperty(ref _libraryGame, value)) return;
            OnPropertyChanged(nameof(HasLibraryGame));
            OnPropertyChanged(nameof(Metadata));
            OnPropertyChanged(nameof(HasMetadata));
        }
    }

    public bool IsStarting
    {
        get => _isStarting;
        internal set
        {
            if (SetProperty(ref _isStarting, value))
            {
                OnPropertyChanged(nameof(PlayLabel));
                OnPropertyChanged(nameof(PlayEnabled));
            }
        }
    }

    public string PlayLabel => IsStarting ? "Starting…" : Card?.Stats?.Running == true ? "Running"
        : GameWorkspaceComposer.PlayLabel(SelectedTarget?.Target);
    public bool PlayEnabled => !IsStarting && CanLaunch && !NeedsFirstBuild && SelectedTarget?.Playable == true
        && Card?.Stats?.Running != true && Card?.Capabilities?.CanLaunch != false;
    public string? PlayHint => PlayEnabled ? null : NeedsFirstBuild ? "Add an instance to play."
        : IsStarting || Card?.Stats?.Running == true ? PlayLabel
        : SelectedTarget?.Target.Detail ?? Card?.InstallDetail ?? Card?.Summary ?? "Choose a playable target.";
    public bool HasAccountPicker => Card?.Capabilities?.UsesAccounts == true;
    public string AccountLabel => Card?.SelectedIdentity is { Kind: LauncherIdentityKinds.Account } account
        ? account.DisplayName : "Sign in";
    internal string AccountConsumer => Card?.Facts.GetValueOrDefault("account.consumer") ?? GameId!;

    private IReadOnlyList<ModuleOffer> _integrations = [];
    public IReadOnlyList<ModuleOffer> Integrations
    {
        get => _integrations;
        internal set
        {
            if (_integrations.SequenceEqual(value)) return;
            _integrations = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasIntegrations));
            OnPropertyChanged(nameof(IntegrationLabel));
        }
    }
    public bool HasIntegrations => Integrations.Count > 0;
    public string IntegrationLabel => Integrations.Count(o => !o.Installed || o.UpdateAvailable) is > 0 and var count
        ? $"Integrations · {count}" : "Integrations";
    public bool NeedsFirstBuild => CanCreateBuild && HasInstances
        && Targets is [{ Target.Kind: GameTargetKind.Global, Installed: false }];
    public bool FirstShelf => NeedsFirstBuild || Layout is { TargetKind: GameTargetKind.Profile }
        && CanCreateBuild && !TargetsHasMore && !Targets.Any(t => t.Target.Kind == GameTargetKind.Profile);
    public string WelcomeTitle => $"Create your first {TargetNoun}";
    public string WelcomeDetail => HasInstances
        ? "Each instance keeps its own game version, mods and settings. You can keep one for friends and another for solo play."
        : "A profile keeps a set of mods together. Create one for friends and another for solo play, then switch between them here.";
    internal GameWorkspaceLayout? Layout => Card?.Capabilities?.Workspace;
    public GameEmblemStyle Emblem => Layout?.Emblem ?? GameEmblemStyle.Layers;
    public bool CompactCatalog => Layout?.Catalog == GameShelfStyle.Compact;
    internal GameCard? Card => _core.Game ?? (LibraryGame?.Card is { } card && card.GameId == GameId ? card : null);
    public WorkspaceTargetViewModel? SelectedTarget { get; private set; }
    public WorkspaceContentProfileViewModel? SelectedProfile { get; private set; }
    public bool HasBuildChoice => Targets.Count > 1 || TargetsHasMore
        || Layout is not null && CanCreateBuild && ShowSelection;
    public bool HasInstances => Layout is { } layout ? layout.TargetKind == GameTargetKind.Instance
        : Card?.Capabilities?.ContributesInstances == true || SelectedTarget?.Target.Kind == GameTargetKind.Instance;
    public string TargetNoun => HasInstances ? "instance" : "profile";
    public string CreateLabel => $"Add {TargetNoun}";
    public string PickerLabel => Targets.Any(t => t.IsLaunchMode)
        ? $"Find modes or {TargetNoun}s" : $"Find {TargetNoun}s";
    public string HomeLabel => Layout?.HomeTitle is { Length: > 0 } title ? title :
        HasInstances ? "Instances" : ShowShelf ? "Profiles" : "Overview";
    public bool ShowShelf => Layout is not null || Targets.Count > 1 && Targets.Any(t => !t.IsLaunchMode)
        || TargetsHasMore || CanCreateBuild || HasInstances;
    public bool ShowSelection => ShowShelf && SelectedTarget is not null && !FirstShelf;
    public bool ShowProfileChoice => !ShowShelf && ContentProfiles.Count > 1;
    public string StatusHeading => ShowSelection ? BuildName : StatusTitle;
    private bool ProfileMods => Layout?.TargetKind == GameTargetKind.Profile && Card?.Capabilities?.HasMods == true;
    public string? ExternalContentUrl => SelectedTarget is { IsLaunchMode: true } mode
        && mode.Target.Facts.TryGetValue("content.url", out var url) && Platform.ExternalLinkService.IsAllowed(url)
        ? url : null;
    public string ExternalContentDetail => SelectedTarget?.Target.Facts.GetValueOrDefault("content.description") ?? "";
    public bool HasExternalContent => ExternalContentUrl is not null;
    public bool NeedsModProfile => ProfileMods && SelectedProfile is null && SelectedTarget?.IsLaunchMode != true;
    private bool ModeContent => SelectedTarget?.Target.HasCapability(GameTargetCapabilities.Content) == true;
    public bool ShowContentList => !BrowsingCatalog && !NeedsModProfile && (SelectedTarget?.IsLaunchMode != true || ModeContent);
    public bool HasContent => SelectedTarget?.IsLaunchMode == true ? HasExternalContent || ModeContent
        : ProfileMods || !FirstShelf && (HasProfiles || ContentProfilesHasMore
        || ContentUpdates.Any(u => u.Available || u.Due || u.Warning.Length != 0));
    public bool CanCreateBuild => Targets.Any(t => t.Target.Rules.CanCreate);
    public bool CanImport => CanCreateBuild && Layout?.Import is { Extensions.Count: > 0 };
    public string ImportHint => Layout?.Import is { } format
        ? $"Drop an archive here · {format.Label}" : string.Empty;
    public bool CanSaveCheckpoint => !FirstShelf && SelectedTarget?.Target.HasCapability(GameTargetCapabilities.Backup) == true;
    public bool ShowInstanceTools => !FirstShelf && InstanceTools.Count > 0;
    public ErrorViewModel? CheckpointError { get; private set; }
    public ErrorViewModel? ContentError { get; private set; }
    public bool HasCheckpointError => CheckpointError is not null;
    public bool HasContentError => ContentError is not null;
    public bool HasCheckpoints => Checkpoints.Count > 0;
    public bool HasProfiles => ContentProfiles.Count > 0;
    public bool ShowUpdateMenu => SelectedProfile is not null && _core.HasLoadedContentUpdates
        && _core.ContentUpdatesError is null && (ContentUpdates.Count > 0 || ContentUpdatesHasMore);
    public bool CanInstallUpdates => ContentUpdates.Any(u => u.Available);
    public string UpdateMenuLabel => CanInstallUpdates ? "Updates available" : "Updates";
    public bool HasFacts => Facts.Count > 0;
    public string ProfileLabel => SelectedProfile?.DisplayName ?? (HasProfiles ? "Choose a profile" : "Updates");
    public string BuildName => SelectedTarget?.Name ?? (IsLoadingWorkspace ? "Loading…" : $"Choose {TargetNoun}");
    public string BuildVersion => SelectedTarget?.Subtitle ?? string.Empty;
    public bool HasVersion => BuildVersion.Length != 0;
    public bool HasLibraryGame => LibraryGame is not null;
    public string Identity => Card?.SelectedIdentity?.DisplayName ?? string.Empty;
    public bool HasIdentity => Identity.Length != 0;
    public string Metadata => string.Join("    ·    ", new[] {
        Presentation.SourceLabel(LibraryGame?.Source ?? Card?.OwningStore ?? Card?.Source),
        LibraryGame is { HasPlayTime: true } row ? row.PlayTime : null,
        LibraryGame?.WhenPlayed }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool HasMetadata => Metadata.Length != 0;
    // The game card's readiness steps describe the default instance, not a local preview.
    private bool PreviewingInstance => SelectedTarget is { Active: false, Target.Kind: GameTargetKind.Instance };
    public string StatusTitle => PreviewingInstance
        ? SelectedTarget!.Installed ? "Installed" : "Setup incomplete"
        : Card?.Stats?.Running == true ? "In game" : GameReady ? "Ready to play" :
            IsLoadingWorkspace ? "Getting ready…" : HasGameError ? "Game unavailable" : "Setup";
    public string StatusDetail => Card?.UnavailableReason?.Message ??
        (PreviewingInstance ? SelectedTarget?.Detail : GameReady ? SelectedTarget?.Detail ?? Card?.InstallDetail :
            !string.IsNullOrWhiteSpace(GameSummary) ? GameSummary : Card?.InstallDetail) ?? string.Empty;
    public IReadOnlyList<GameReadinessStep> SetupSteps => Card?.Steps ?? [];
    public bool ShowSteps => !PreviewingInstance && !GameReady && SetupSteps.Count > 0;
    public bool HasStatusDetail => !string.IsNullOrWhiteSpace(StatusDetail);
    public bool HasActivity => Card?.Stats?.SessionCount > 0;
    public string Sessions => Card?.Stats?.SessionCount.ToString() ?? string.Empty;
    public string LastSession => Duration(Card?.Stats?.LastSessionSeconds ?? 0);
    public string LongestSession => Duration(Card?.Stats?.LongestSessionSeconds ?? 0);
    private static string Duration(long seconds) => seconds >= 3600 ? $"{seconds / 3600} h {seconds / 60 % 60} min" :
        seconds >= 60 ? $"{seconds / 60} min" : $"{seconds} s";

    public string Page
    {
        get => _page;
        internal set
        {
            if (!SetProperty(ref _page, value)) return;
            ResetContentFilters();
            SyncCatalogContext();
            RefreshContent();
            OnAllPropertiesChanged();
        }
    }
    public bool IsOverview => Page.Length == 0;
    public bool IsContent => Page == "content" || Page.StartsWith("content:", StringComparison.Ordinal);
    public bool IsTools => Page == "tools";
    public IReadOnlyList<GameDestination> Extensions
    {
        get => _extensions;
        internal set
        {
            if (SetProperty(ref _extensions, value))
                OnPropertyChanged(nameof(HasExtensions));
        }
    }
    public bool HasExtensions => Extensions.Count != 0;
    private IReadOnlyList<GameDestination> _instanceTools = [];
    public IReadOnlyList<GameDestination> InstanceTools
    {
        get => _instanceTools;
        internal set
        {
            if (SetProperty(ref _instanceTools, value))
                OnPropertyChanged(nameof(ShowInstanceTools));
        }
    }
}
