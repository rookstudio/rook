using System.Globalization;
using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One compact status badge rendered by the module manager matrix.</summary>
public sealed record ModuleBadgeViewModel(
    string Text,
    bool Positive = false,
    bool Warning = false,
    bool Error = false);

/// <summary>One read-only label/value fact rendered by a module or registry offer row.</summary>
public sealed record ModuleFactViewModel(string Label, string Value);

/// <summary>One declarative game contribution projected from an installed module.</summary>
public sealed class ModuleGameViewModel
{
    /// <summary>Creates a game contribution projection.</summary>
    public ModuleGameViewModel(ModuleGameSummary game)
    {
        ArgumentNullException.ThrowIfNull(game);
        Id = game.Id;
        Name = string.IsNullOrWhiteSpace(game.Name) ? game.Id : game.Name;
        Display = string.Equals(Name, Id, StringComparison.Ordinal) ? Name : $"{Name} ({Id})";
        var details = new List<string>();
        if (game.StoreIds is { Count: > 0 })
        {
            foreach (var pair in game.StoreIds.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                details.Add($"{pair.Key}: {pair.Value}");
        }
        if (!string.IsNullOrWhiteSpace(game.Executable))
            details.Add("executable: " + game.Executable);
        if (game.Roots is { Count: > 0 })
            details.Add("roots: " + string.Join(", ", game.Roots));
        if (game.Tools is { Count: > 0 })
            details.Add("tools: " + string.Join(", ", game.Tools));
        Details = string.Join(" · ", details);
        HasDetails = Details.Length > 0;
    }

    /// <summary>Game id contributed by the module.</summary>
    public string Id { get; }

    /// <summary>Declared game name.</summary>
    public string Name { get; }

    /// <summary>Display label distinguishing name and id when they differ.</summary>
    public string Display { get; }

    /// <summary>Additional store, executable, root and tool facts.</summary>
    public string Details { get; }

    /// <summary>Whether additional game facts are present.</summary>
    public bool HasDetails { get; }
}

/// <summary>One installed module row with classification, badges, contribution facts and
/// selection forwarding.</summary>
public sealed class ModuleInstalledItemViewModel
{
    /// <summary>Creates an installed module projection from its Core row.</summary>
    public ModuleInstalledItemViewModel(
        ModuleInstalledRow row,
        Action<string> selectModule)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(selectModule);
        Id = row.Id;
        Version = row.Version;
        Kind = row.Kind;
        Distribution = row.Distribution;
        Origin = row.Origin;
        Root = row.Root;
        Execution = row.Execution;
        Signed = row.Signed;
        Verification = row.Verification;
        IsBundled = row.IsBundled;
        IsDuplicate = row.IsDuplicate;
        IsSelected = row.IsSelected;
        AuditObserved = row.AuditObserved;
        AuditHealthy = row.AuditHealthy;
        HasAuditIssues = row.HasAuditIssues;
        HasHealth = row.HasHealth;
        HealthState = row.HealthState;
        HealthErrors = string.Join("; ", row.HealthErrors);
        HasHealthErrors = row.HasHealthErrors;
        Permissions = row.Permissions;
        Settings = row.Settings;
        Capabilities = row.Capabilities;
        Games = row.Games.Select(game => new ModuleGameViewModel(game)).ToArray();
        HasGames = Games.Count > 0;
        HasCapabilities = row.HasCapabilities;
        HasSettings = row.HasSettings;
        HasPermissions = row.HasPermissions;
        CapabilitiesText = row.Capabilities.Count == 0 ? "None" : string.Join(", ", row.Capabilities);
        SettingsText = row.Settings.Count == 0 ? "None" : string.Join(", ", row.Settings);
        PermissionsText = row.Permissions.Count == 0 ? "None" : string.Join(", ", row.Permissions);
        Facts =
        [
            new ModuleFactViewModel("Version", Version),
            new ModuleFactViewModel("Kind", Kind),
            new ModuleFactViewModel("Distribution", Distribution),
            new ModuleFactViewModel("Origin", Origin),
            new ModuleFactViewModel("Root", Root),
            new ModuleFactViewModel("Execution", Execution),
        ];
        Badges = BuildBadges(row);
        SelectCommand = new RelayCommand(() => selectModule(Id));
    }

    /// <summary>Module id.</summary>
    public string Id { get; }

    /// <summary>Module version.</summary>
    public string Version { get; }

    /// <summary>Module kind.</summary>
    public string Kind { get; }

    /// <summary>Typed distribution token.</summary>
    public string Distribution { get; }

    /// <summary>Module origin.</summary>
    public string Origin { get; }

    /// <summary>Load root that supplied the module.</summary>
    public string Root { get; }

    /// <summary>Execution mode token.</summary>
    public string Execution { get; }

    /// <summary>Whether the module has a signature.</summary>
    public bool Signed { get; }

    /// <summary>Verification state.</summary>
    public string Verification { get; }

    /// <summary>Whether the module is grouped as bundled/default-on.</summary>
    public bool IsBundled { get; }

    /// <summary>Whether the inventory flagged this module id as duplicated across roots.</summary>
    public bool IsDuplicate { get; }

    /// <summary>Observed health state.</summary>
    public string HealthState { get; }

    /// <summary>Observed health errors text.</summary>
    public string HealthErrors { get; }

    /// <summary>Whether health observation exists for this module.</summary>
    public bool HasHealth { get; }

    /// <summary>Whether the observed health state carries errors.</summary>
    public bool HasHealthErrors { get; }

    /// <summary>Whether the inventory audit observation was available.</summary>
    public bool AuditObserved { get; }

    /// <summary>Whether the inventory audit observation was healthy.</summary>
    public bool AuditHealthy { get; }

    /// <summary>Whether the inventory audit observation reported issues.</summary>
    public bool HasAuditIssues { get; }

    /// <summary>Whether this row is selected.</summary>
    public bool IsSelected { get; }

    /// <summary>Declared permissions.</summary>
    public IReadOnlyList<string> Permissions { get; }

    /// <summary>Declared deployment settings.</summary>
    public IReadOnlyList<string> Settings { get; }

    /// <summary>Declared capabilities.</summary>
    public IReadOnlyList<string> Capabilities { get; }

    /// <summary>Declared game contributions.</summary>
    public IReadOnlyList<ModuleGameViewModel> Games { get; }

    /// <summary>Whether any game contribution is declared.</summary>
    public bool HasGames { get; }

    /// <summary>Whether any capability is declared.</summary>
    public bool HasCapabilities { get; }

    /// <summary>Whether any setting is declared.</summary>
    public bool HasSettings { get; }

    /// <summary>Whether any permission is declared.</summary>
    public bool HasPermissions { get; }

    /// <summary>Comma-separated declared capability tokens.</summary>
    public string CapabilitiesText { get; }

    /// <summary>Comma-separated declared setting keys.</summary>
    public string SettingsText { get; }

    /// <summary>Comma-separated declared permission tokens.</summary>
    public string PermissionsText { get; }

    /// <summary>Identity and location facts for the status matrix.</summary>
    public IReadOnlyList<ModuleFactViewModel> Facts { get; }

    /// <summary>Status badges for trust, health, audit, duplication and selection.</summary>
    public IReadOnlyList<ModuleBadgeViewModel> Badges { get; }

    /// <summary>Accessible name for the row's Details button, naming the module id.</summary>
    public string DetailsAutomationName => $"Inspect details for module {Id}";

    /// <summary>Selects this module for read-only detail.</summary>
    public ICommand SelectCommand { get; }

    private static IReadOnlyList<ModuleBadgeViewModel> BuildBadges(ModuleInstalledRow row)
    {
        var badges = new List<ModuleBadgeViewModel>();
        var verification = string.IsNullOrWhiteSpace(row.Verification)
            ? string.Empty
            : " · " + row.Verification;
        badges.Add(row.Signed
            ? new ModuleBadgeViewModel("Signed" + verification, Positive: true)
            : new ModuleBadgeViewModel("Unsigned" + verification, Warning: true));
        if (row.IsDuplicate)
            badges.Add(new ModuleBadgeViewModel("Duplicate id", Error: true));
        if (row.AuditObserved)
        {
            badges.Add(row.AuditHealthy
                ? new ModuleBadgeViewModel("Audit healthy", Positive: true)
                : new ModuleBadgeViewModel("Audit issues", Error: true));
        }
        if (row.HasHealth)
        {
            var state = string.IsNullOrWhiteSpace(row.HealthState) ? "observed" : row.HealthState.Trim();
            if (row.HasHealthErrors)
            {
                var count = row.HealthErrors.Count;
                badges.Add(new ModuleBadgeViewModel(
                    $"Health: {state} ({count} error{(count == 1 ? string.Empty : "s")})",
                    Error: true));
            }
            else
            {
                var normalized = state.ToLowerInvariant();
                badges.Add(normalized switch
                {
                    "loaded" or "resolved" => new ModuleBadgeViewModel(
                        $"Health: {state}", Positive: true),
                    "failed" or "quarantined" => new ModuleBadgeViewModel(
                        $"Health: {state}", Error: true),
                    _ => new ModuleBadgeViewModel(
                        $"Health: {state}", Warning: true),
                });
            }
        }
        else
        {
            badges.Add(new ModuleBadgeViewModel("Health not observed"));
        }
        if (row.IsSelected)
            badges.Add(new ModuleBadgeViewModel("Selected", Positive: true));
        return badges;
    }
}

/// <summary>One dependency range declared by a registry offer.</summary>
public sealed class ModuleOfferDependencyViewModel
{
    /// <summary>Creates a dependency projection.</summary>
    public ModuleOfferDependencyViewModel(string id, string range)
    {
        Id = id;
        Range = range;
        Text = string.IsNullOrWhiteSpace(range) || string.Equals(range, "*", StringComparison.Ordinal)
            ? id
            : $"{id} {range}";
    }

    /// <summary>Dependency module id.</summary>
    public string Id { get; }

    /// <summary>Dependency version range.</summary>
    public string Range { get; }

    /// <summary>Display text for the dependency range.</summary>
    public string Text { get; }
}

/// <summary>One registry offer row with classification, flags, dependencies, platforms and
/// installed/update state.</summary>
public sealed class ModuleRegistryOfferViewModel
{
    /// <summary>Creates an offer projection from its Core row.</summary>
    public ModuleRegistryOfferViewModel(ModuleRegistryOfferRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Id = row.Id;
        Version = row.Version;
        Kind = row.Kind;
        DisplayName = string.IsNullOrWhiteSpace(row.DisplayName) ? row.Id : row.DisplayName;
        Summary = row.Summary;
        Installed = row.Installed;
        InstalledVersion = row.InstalledVersion ?? string.Empty;
        UpdateAvailable = row.UpdateAvailable;
        IsDefault = row.IsDefault;
        IsOptional = row.IsOptional;
        Group = row.Group ?? string.Empty;
        HasGroup = row.HasGroup;
        Source = row.Source ?? string.Empty;
        HasSource = !string.IsNullOrWhiteSpace(Source);
        License = row.License ?? string.Empty;
        HasLicense = !string.IsNullOrWhiteSpace(License);
        Homepage = row.Homepage ?? string.Empty;
        HasHomepage = !string.IsNullOrWhiteSpace(Homepage);
        Platforms = row.Platforms;
        Tags = row.Tags;
        PlatformsText = row.Platforms.Count == 0 ? "All platforms" : string.Join(", ", row.Platforms);
        TagsText = row.Tags.Count == 0 ? "None" : string.Join(", ", row.Tags);
        Dependencies = row.Dependencies
            .Select(dependency => new ModuleOfferDependencyViewModel(dependency.Id, dependency.Range))
            .ToArray();
        HasDependencies = Dependencies.Count > 0;
        HasPlatforms = row.HasPlatforms;
        HasTags = row.HasTags;
        StateText = !Installed
            ? "Not installed"
            : UpdateAvailable
                ? InstalledVersion.Length == 0
                    ? "Update available"
                    : $"Update available from {InstalledVersion}"
                : InstalledVersion.Length == 0
                    ? "Installed"
                    : $"Installed {InstalledVersion}";
        var facts = new List<ModuleFactViewModel>
        {
            new("Kind", Kind),
            new("State", StateText),
            new("Group", HasGroup ? Group : "Ungrouped"),
            new("Platforms", PlatformsText),
            new("Tags", TagsText),
        };
        if (HasSource)
            facts.Add(new ModuleFactViewModel("Source", Source));
        if (HasLicense)
            facts.Add(new ModuleFactViewModel("License", License));
        if (HasHomepage)
            facts.Add(new ModuleFactViewModel("Homepage", Homepage));
        Facts = facts;
        var badges = new List<ModuleBadgeViewModel>();
        if (IsDefault)
            badges.Add(new ModuleBadgeViewModel("Default", Positive: true));
        if (IsOptional)
            badges.Add(new ModuleBadgeViewModel("Optional"));
        if (HasGroup)
            badges.Add(new ModuleBadgeViewModel($"Group: {Group}"));
        if (Installed)
        {
            badges.Add(new ModuleBadgeViewModel(
                InstalledVersion.Length == 0 ? "Installed" : $"Installed {InstalledVersion}",
                Positive: true));
        }
        else
        {
            badges.Add(new ModuleBadgeViewModel("Not installed"));
        }
        if (UpdateAvailable)
            badges.Add(new ModuleBadgeViewModel("Update available", Warning: true));
        Badges = badges;
    }

    /// <summary>Offer id.</summary>
    public string Id { get; }

    /// <summary>Offer version.</summary>
    public string Version { get; }

    /// <summary>Offer kind token.</summary>
    public string Kind { get; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; }

    /// <summary>Summary text.</summary>
    public string Summary { get; }

    /// <summary>Whether the module is installed.</summary>
    public bool Installed { get; }

    /// <summary>Installed version when present.</summary>
    public string InstalledVersion { get; }

    /// <summary>Whether an update is available.</summary>
    public bool UpdateAvailable { get; }

    /// <summary>Whether the registry flags the offer as default.</summary>
    public bool IsDefault { get; }

    /// <summary>Whether the registry flags the offer as optional.</summary>
    public bool IsOptional { get; }

    /// <summary>Registry group label when present.</summary>
    public string Group { get; }

    /// <summary>Whether the offer carries a group label.</summary>
    public bool HasGroup { get; }

    /// <summary>Offer source when present.</summary>
    public string Source { get; }

    /// <summary>Whether a source label is present.</summary>
    public bool HasSource { get; }

    /// <summary>Offer license when present.</summary>
    public string License { get; }

    /// <summary>Whether a license label is present.</summary>
    public bool HasLicense { get; }

    /// <summary>Offer homepage when present.</summary>
    public string Homepage { get; }

    /// <summary>Whether a homepage label is present.</summary>
    public bool HasHomepage { get; }

    /// <summary>Declared dependencies.</summary>
    public IReadOnlyList<ModuleOfferDependencyViewModel> Dependencies { get; }

    /// <summary>Whether dependencies are declared.</summary>
    public bool HasDependencies { get; }

    /// <summary>Compatible platforms declared by the offer.</summary>
    public IReadOnlyList<string> Platforms { get; }

    /// <summary>Whether explicit platforms are declared.</summary>
    public bool HasPlatforms { get; }

    /// <summary>Offer tags.</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>Whether tags are declared.</summary>
    public bool HasTags { get; }

    /// <summary>Platforms display text, or All platforms when unrestricted.</summary>
    public string PlatformsText { get; }

    /// <summary>Tags display text.</summary>
    public string TagsText { get; }

    /// <summary>Installed/update state display text.</summary>
    public string StateText { get; }

    /// <summary>Identity, state, platform and license facts.</summary>
    public IReadOnlyList<ModuleFactViewModel> Facts { get; }

    /// <summary>Default, optional, group, installed and update badges.</summary>
    public IReadOnlyList<ModuleBadgeViewModel> Badges { get; }
}

/// <summary>One installed module group section with display title and rows.</summary>
public sealed class ModuleInstalledGroupViewModel
{
    /// <summary>Creates a group projection over the shared row view models.</summary>
    public ModuleInstalledGroupViewModel(
        ModuleInstalledGroup group,
        IReadOnlyList<ModuleInstalledItemViewModel> modules)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(modules);
        Key = group.Group == ModuleInstallGroup.Bundled ? "bundled" : "registry";
        Title = group.Group == ModuleInstallGroup.Bundled
            ? "Bundled modules"
            : "Installed from registry";
        Subtitle = group.Group == ModuleInstallGroup.Bundled
            ? "Default-on modules shipped with the launcher."
            : "Modules installed from the verified registry or a user root.";
        Modules = modules;
        Count = modules.Count;
        CountText = modules.Count == 1 ? "1 module" : $"{modules.Count} modules";
        HasModules = modules.Count > 0;
    }

    /// <summary>Stable group key.</summary>
    public string Key { get; }

    /// <summary>Display title.</summary>
    public string Title { get; }

    /// <summary>Short group explanation.</summary>
    public string Subtitle { get; }

    /// <summary>Modules in loaded page order.</summary>
    public IReadOnlyList<ModuleInstalledItemViewModel> Modules { get; }

    /// <summary>Number of modules in the group.</summary>
    public int Count { get; }

    /// <summary>Display count text.</summary>
    public string CountText { get; }

    /// <summary>Whether the group has any modules.</summary>
    public bool HasModules { get; }
}

/// <summary>One registry section with display title and offer rows.</summary>
public sealed class ModuleRegistryGroupViewModel
{
    /// <summary>Creates a registry section projection over the shared offer rows.</summary>
    public ModuleRegistryGroupViewModel(
        ModuleRegistryGroup group,
        IReadOnlyList<ModuleRegistryOfferViewModel> offers)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(offers);
        Key = group.Key;
        Title = group.Section switch
        {
            ModuleOfferSection.Default => "Default offers",
            ModuleOfferSection.Group => group.GroupName ?? "Grouped offers",
            ModuleOfferSection.Optional => "Optional offers",
            _ => "Available offers",
        };
        Subtitle = group.Section switch
        {
            ModuleOfferSection.Default => "Registry offers flagged as default.",
            ModuleOfferSection.Group => $"Registry offers in group \"{group.GroupName}\".",
            ModuleOfferSection.Optional => "Optional registry offers without a named group.",
            _ => "Other verified registry offers.",
        };
        Offers = offers;
        Count = offers.Count;
        CountText = offers.Count == 1 ? "1 offer" : $"{offers.Count} offers";
        HasOffers = offers.Count > 0;
    }

    /// <summary>Stable section key.</summary>
    public string Key { get; }

    /// <summary>Display section title.</summary>
    public string Title { get; }

    /// <summary>Short section explanation.</summary>
    public string Subtitle { get; }

    /// <summary>Offers in loaded page order.</summary>
    public IReadOnlyList<ModuleRegistryOfferViewModel> Offers { get; }

    /// <summary>Number of offers in the section.</summary>
    public int Count { get; }

    /// <summary>Display count text.</summary>
    public string CountText { get; }

    /// <summary>Whether the section has any offers.</summary>
    public bool HasOffers { get; }
}

/// <summary>One child registry source observation.</summary>
public sealed class ModuleRegistrySourceViewModel
{
    /// <summary>Creates a source projection.</summary>
    public ModuleRegistrySourceViewModel(ModuleRegistrySourceInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Name = source.Name;
        Source = source.Source;
        Stale = source.Stale;
        StateText = source.Stale ? "stale" : "fresh";
        Warning = source.Warning ?? string.Empty;
        HasWarning = Warning.Length > 0;
    }

    /// <summary>Registry display name.</summary>
    public string Name { get; }

    /// <summary>Registry source location.</summary>
    public string Source { get; }

    /// <summary>Whether the child registry is stale.</summary>
    public bool Stale { get; }

    /// <summary>Freshness text.</summary>
    public string StateText { get; }

    /// <summary>Source warning when present.</summary>
    public string Warning { get; }

    /// <summary>Whether a warning is present.</summary>
    public bool HasWarning { get; }
}

/// <summary>Last terminal unsandboxed module action outcome projected for the UI. The durable
/// grant/revocation state stays visible even when the operation failed because a daemon reload
/// failed; for example a revocation remains <see cref="Revoked"/> and <see cref="RestartRequired"/>.</summary>
public sealed class ModuleUnsandboxedResultViewModel
{
    /// <summary>Creates a projection from the terminal typed outcome and optional operation error.</summary>
    public ModuleUnsandboxedResultViewModel(
        ModuleUnsandboxedOutcome? outcome,
        ApiError? error)
    {
        Outcome = outcome;
        if (outcome is not null)
        {
            Action = outcome.Action;
            ModuleId = outcome.ModuleId;
            Version = outcome.Version;
            Granted = outcome.Granted;
            Revoked = outcome.Revoked;
            GrantId = outcome.GrantId ?? string.Empty;
            State = outcome.State;
            Changed = outcome.Changed;
            Activated = outcome.Activated;
            RestartRequired = outcome.RestartRequired;
            CatalogGeneration = outcome.CatalogGeneration;
            Warnings = outcome.Warnings;
            ReloadDiagnostics = outcome.ReloadDiagnostics
                .Select(item => new DiagnosticRowViewModel(ErrorPresenter.PresentDiagnostic(item)))
                .ToArray();
        }
        else
        {
            Action = string.Empty;
            ModuleId = string.Empty;
            Version = string.Empty;
            GrantId = string.Empty;
            State = string.Empty;
            CatalogGeneration = string.Empty;
            Warnings = [];
            ReloadDiagnostics = [];
        }
        Error = error;
        ErrorCode = error?.Code ?? string.Empty;
        ErrorMessage = error is null ? string.Empty : ApiRedaction.RedactText(error.Message);
        Summary = BuildSummary(outcome, error);
    }

    /// <summary>Raw terminal outcome, when available.</summary>
    public ModuleUnsandboxedOutcome? Outcome { get; }

    /// <summary>Action token reported by the outcome (<c>grant</c> or <c>revoke</c>).</summary>
    public string Action { get; }

    /// <summary>Module id bound by the outcome.</summary>
    public string ModuleId { get; }

    /// <summary>Module version bound by the outcome.</summary>
    public string Version { get; }

    /// <summary>Whether the outcome reports a durable grant.</summary>
    public bool Granted { get; }

    /// <summary>Whether the outcome reports a durable revocation/tombstone.</summary>
    public bool Revoked { get; }

    /// <summary>Grant id when present.</summary>
    public string GrantId { get; }

    /// <summary>Grant state token.</summary>
    public string State { get; }

    /// <summary>Whether durable state changed.</summary>
    public bool Changed { get; }

    /// <summary>Whether the current generation activated the module.</summary>
    public bool Activated { get; }

    /// <summary>Whether a restart is required before the revocation takes effect in placement.</summary>
    public bool RestartRequired { get; }

    /// <summary>Catalog generation reported by the outcome.</summary>
    public string CatalogGeneration { get; }

    /// <summary>Warnings reported by the outcome.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Reload diagnostics reported by the terminal outcome.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> ReloadDiagnostics { get; }

    /// <summary>Terminal operation error when present.</summary>
    public ApiError? Error { get; }

    /// <summary>Terminal error code when present.</summary>
    public string ErrorCode { get; }

    /// <summary>Redacted terminal error message when present.</summary>
    public string ErrorMessage { get; }

    /// <summary>Truthful human-readable summary retaining durable state and reload-failure error.</summary>
    public string Summary { get; }

    /// <summary>Whether an error accompanied the outcome.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether the outcome reported a revocation.</summary>
    public bool IsRevoke => string.Equals(Action, "revoke", StringComparison.Ordinal)
        || Revoked;

    private static string BuildSummary(ModuleUnsandboxedOutcome? outcome, ApiError? error)
    {
        if (outcome is null)
        {
            if (error is null)
                return string.Empty;
            return $"{error.Code}: {ApiRedaction.RedactText(error.Message)}";
        }
        var action = string.IsNullOrWhiteSpace(outcome.Action) ? "unsandboxed" : outcome.Action;
        var verb = outcome.Revoked
            ? "revoked"
            : outcome.Granted
                ? "granted"
                : action;
        var parts = new List<string>
        {
            $"{action} {outcome.ModuleId} {outcome.Version}".Trim(),
            verb,
            $"state {outcome.State}",
        };
        if (outcome.RestartRequired)
            parts.Add("restart required");
        if (outcome.Activated)
            parts.Add("activated");
        if (!string.IsNullOrWhiteSpace(outcome.CatalogGeneration))
            parts.Add($"catalog {outcome.CatalogGeneration}");
        if (error is not null)
            parts.Add($"{error.Code}: {ApiRedaction.RedactText(error.Message)}");
        return string.Join(" · ", parts);
    }
}

/// <summary>UI-thread adapter for the module manager surface. It groups and projects typed Core
/// inventory and registry facts for compiled bindings and exposes reviewed per-module unsandboxed
/// grant/revoke plan commands over the typed daemon API. Generic install, update, remove and
/// rollback controls remain unavailable and are reported as such.</summary>
public sealed class ModulesScreenViewModel : ObservableObject
{
    private readonly ModulesViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private readonly Action<string> _requestUnsandboxedGrant;
    private readonly Action<string> _requestUnsandboxedRevoke;
    private IReadOnlyList<ModuleInstalledItemViewModel> _installed = [];
    private IReadOnlyList<ModuleInstalledGroupViewModel> _installedGroups = [];
    private IReadOnlyList<ModuleBadgeViewModel> _inventoryBadges = [];
    private IReadOnlyList<ModuleRegistryOfferViewModel> _registryOffers = [];
    private IReadOnlyList<ModuleRegistryGroupViewModel> _registryGroups = [];
    private IReadOnlyList<ModuleRegistrySourceViewModel> _registrySources = [];
    private IReadOnlyList<string> _warnings = [];
    private IReadOnlyList<string> _duplicateIds = [];
    private IReadOnlyList<string> _bundledRoots = [];
    private IReadOnlyList<string> _selectedWarnings = [];
    private ModuleInstalledItemViewModel? _selectedModuleDetails;
    private ErrorViewModel? _installedError;
    private ErrorViewModel? _registryError;
    private ErrorViewModel? _detailError;
    private bool _isInstalledTab;
    private bool _isRegistryTab;
    private bool _hasLoadedInstalled;
    private bool _isLoadingInstalled;
    private bool _isInitialLoadingInstalled;
    private bool _isRefreshingInstalled;
    private bool _isLoadingMoreInstalled;
    private bool _isInstalledEmpty;
    private bool _installedHasMore;
    private bool _hasLoadedRegistry;
    private bool _isLoadingRegistry;
    private bool _isInitialLoadingRegistry;
    private bool _isRefreshingRegistry;
    private bool _isLoadingMoreRegistry;
    private bool _isRegistryEmpty;
    private bool _registryHasMore;
    private bool _hasWarnings;
    private bool _hasDuplicateIds;
    private bool _hasBundledRoots;
    private bool _hasSelectedWarnings;
    private bool _hasRegistrySources;
    private bool _isDetailPlaceholder;
    private string _trustMode = string.Empty;
    private string _modulesRoot = string.Empty;
    private string _healthAvailable = string.Empty;
    private string _auditHealthy = string.Empty;
    private string _auditErrors = string.Empty;
    private string _auditNotes = string.Empty;
    private string _observedAt = string.Empty;
    private string _registryName = string.Empty;
    private string _registrySource = string.Empty;
    private string _registryIssuedAt = string.Empty;
    private string _registryExpiresAt = string.Empty;
    private bool _registryStale;
    private string _registryWarning = string.Empty;
    private string _registryHiddenForPlatform = string.Empty;
    private string? _selectedModuleId;
    private string _selectedModuleTitle = string.Empty;
    private string _selectedModuleVersion = string.Empty;
    private string _selectedModuleDescription = string.Empty;
    private bool _hasSelectedModule;
    private bool _isLoadingDetail;
    private string _selectedAuditSummary = string.Empty;
    private string _selectedHealthState = string.Empty;
    private string _selectedHealthErrors = string.Empty;
    private string _readOnlyNotice = string.Empty;
    private ModuleUnsandboxedResultViewModel? _lastUnsandboxedResult;

    /// <summary>Creates the modules screen adapter.</summary>
    public ModulesScreenViewModel(
        ModulesViewModel core,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        Action<string> requestUnsandboxedGrant,
        Action<string> requestUnsandboxedRevoke)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        ArgumentNullException.ThrowIfNull(requestUnsandboxedGrant);
        ArgumentNullException.ThrowIfNull(requestUnsandboxedRevoke);
        _core = core;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        _requestUnsandboxedGrant = requestUnsandboxedGrant;
        _requestUnsandboxedRevoke = requestUnsandboxedRevoke;
        ShowInstalledTabCommand = new AsyncRelayCommand(() => SelectTabAsync(ModulesTab.Installed));
        ShowRegistryTabCommand = new AsyncRelayCommand(() => SelectTabAsync(ModulesTab.Registry));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadMoreInstalledCommand = new AsyncRelayCommand(LoadMoreInstalledAsync);
        LoadMoreRegistryCommand = new AsyncRelayCommand(LoadMoreRegistryAsync);
        RequestUnsandboxedGrantCommand = new RelayCommand(
            RequestUnsandboxedGrant,
            () => CanRequestUnsandboxed);
        RequestUnsandboxedRevokeCommand = new RelayCommand(
            RequestUnsandboxedRevoke,
            () => CanRequestUnsandboxed);
        Refresh();
    }

    /// <summary>Whether the installed tab is active.</summary>
    public bool IsInstalledTab
    {
        get => _isInstalledTab;
        private set => SetProperty(ref _isInstalledTab, value);
    }

    /// <summary>Whether the registry tab is active.</summary>
    public bool IsRegistryTab
    {
        get => _isRegistryTab;
        private set => SetProperty(ref _isRegistryTab, value);
    }

    /// <summary>False: generic module install, update, remove and rollback controls remain
    /// unavailable in this surface.</summary>
    public bool CanMutate => false;

    /// <summary>True: per-module unsandboxed grant/revoke plan actions are available for a selected
    /// installed module through the typed unsandboxed plan API.</summary>
    public bool CanManageUnsandboxed => true;

    /// <summary>Whether the selected installed module can request an unsandboxed plan.</summary>
    public bool CanRequestUnsandboxed => HasSelectedModule
        && !string.IsNullOrWhiteSpace(SelectedModuleId);

    /// <summary>Generic mutation capability notice derived from the Core typed refusal. It is
    /// distinct from the available per-module unsandboxed grant/revoke actions.</summary>
    public string ReadOnlyNotice
    {
        get => _readOnlyNotice;
        private set => SetProperty(ref _readOnlyNotice, value);
    }

    /// <summary>Last terminal unsandboxed module action outcome, retained on this surface.</summary>
    public ModuleUnsandboxedResultViewModel? LastUnsandboxedResult
    {
        get => _lastUnsandboxedResult;
        private set
        {
            if (SetProperty(ref _lastUnsandboxedResult, value))
            {
                OnPropertyChanged(nameof(HasLastUnsandboxedResult));
                OnPropertyChanged(nameof(LastUnsandboxedOutcomeText));
            }
        }
    }

    /// <summary>Whether a terminal unsandboxed outcome is present.</summary>
    public bool HasLastUnsandboxedResult => LastUnsandboxedResult is not null;

    /// <summary>Truthful summary of the last unsandboxed result including durable state and error.</summary>
    public string LastUnsandboxedOutcomeText => LastUnsandboxedResult?.Summary ?? string.Empty;

    /// <summary>All installed modules in loaded page order.</summary>
    public IReadOnlyList<ModuleInstalledItemViewModel> InstalledModules
    {
        get => _installed;
        private set => SetProperty(ref _installed, value);
    }

    /// <summary>Installed modules grouped deterministically as bundled and registry-installed.</summary>
    public IReadOnlyList<ModuleInstalledGroupViewModel> InstalledGroups
    {
        get => _installedGroups;
        private set => SetProperty(ref _installedGroups, value);
    }

    /// <summary>Inventory trust, audit, health, root and observation badges.</summary>
    public IReadOnlyList<ModuleBadgeViewModel> InventoryBadges
    {
        get => _inventoryBadges;
        private set => SetProperty(ref _inventoryBadges, value);
    }

    /// <summary>Registry offers in loaded page order.</summary>
    public IReadOnlyList<ModuleRegistryOfferViewModel> RegistryOffers
    {
        get => _registryOffers;
        private set => SetProperty(ref _registryOffers, value);
    }

    /// <summary>Registry offers grouped deterministically by Default, group, Optional and
    /// Available sections.</summary>
    public IReadOnlyList<ModuleRegistryGroupViewModel> RegistryGroups
    {
        get => _registryGroups;
        private set => SetProperty(ref _registryGroups, value);
    }

    /// <summary>Child registry sources observed with the displayed registry page.</summary>
    public IReadOnlyList<ModuleRegistrySourceViewModel> RegistrySources
    {
        get => _registrySources;
        private set => SetProperty(ref _registrySources, value);
    }

    /// <summary>Whether child registry sources are visible.</summary>
    public bool HasRegistrySources
    {
        get => _hasRegistrySources;
        private set => SetProperty(ref _hasRegistrySources, value);
    }

    /// <summary>Installed inventory warnings.</summary>
    public IReadOnlyList<string> Warnings
    {
        get => _warnings;
        private set => SetProperty(ref _warnings, value);
    }

    /// <summary>Whether inventory warnings are visible.</summary>
    public bool HasWarnings
    {
        get => _hasWarnings;
        private set => SetProperty(ref _hasWarnings, value);
    }

    /// <summary>Duplicate module ids.</summary>
    public IReadOnlyList<string> DuplicateIds
    {
        get => _duplicateIds;
        private set => SetProperty(ref _duplicateIds, value);
    }

    /// <summary>Whether duplicate module ids are visible.</summary>
    public bool HasDuplicateIds
    {
        get => _hasDuplicateIds;
        private set => SetProperty(ref _hasDuplicateIds, value);
    }

    /// <summary>Bundled module roots.</summary>
    public IReadOnlyList<string> BundledRoots
    {
        get => _bundledRoots;
        private set => SetProperty(ref _bundledRoots, value);
    }

    /// <summary>Whether bundled module roots are present.</summary>
    public bool HasBundledRoots
    {
        get => _hasBundledRoots;
        private set => SetProperty(ref _hasBundledRoots, value);
    }

    /// <summary>Selected module warnings.</summary>
    public IReadOnlyList<string> SelectedWarnings
    {
        get => _selectedWarnings;
        private set => SetProperty(ref _selectedWarnings, value);
    }

    /// <summary>Whether selected module warnings are present.</summary>
    public bool HasSelectedWarnings
    {
        get => _hasSelectedWarnings;
        private set => SetProperty(ref _hasSelectedWarnings, value);
    }

    /// <summary>Installed query error.</summary>
    public ErrorViewModel? InstalledError
    {
        get => _installedError;
        private set
        {
            if (SetProperty(ref _installedError, value))
                OnPropertyChanged(nameof(HasInstalledError));
        }
    }

    /// <summary>Whether an installed query error is present.</summary>
    public bool HasInstalledError => InstalledError is not null;

    /// <summary>Registry query error.</summary>
    public ErrorViewModel? RegistryError
    {
        get => _registryError;
        private set
        {
            if (SetProperty(ref _registryError, value))
                OnPropertyChanged(nameof(HasRegistryError));
        }
    }

    /// <summary>Whether a registry query error is present.</summary>
    public bool HasRegistryError => RegistryError is not null;

    /// <summary>Detail query error.</summary>
    public ErrorViewModel? DetailError
    {
        get => _detailError;
        private set
        {
            if (SetProperty(ref _detailError, value))
                OnPropertyChanged(nameof(HasDetailError));
        }
    }

    /// <summary>Whether a detail query error is present.</summary>
    public bool HasDetailError => DetailError is not null;

    /// <summary>Whether a first installed page loaded.</summary>
    public bool HasLoadedInstalled
    {
        get => _hasLoadedInstalled;
        private set => SetProperty(ref _hasLoadedInstalled, value);
    }

    /// <summary>Whether installed loading is in flight.</summary>
    public bool IsLoadingInstalled
    {
        get => _isLoadingInstalled;
        private set => SetProperty(ref _isLoadingInstalled, value);
    }

    /// <summary>Whether the first installed page is loading.</summary>
    public bool IsInitialLoadingInstalled
    {
        get => _isInitialLoadingInstalled;
        private set => SetProperty(ref _isInitialLoadingInstalled, value);
    }

    /// <summary>Whether a loaded installed page is refreshing in place.</summary>
    public bool IsRefreshingInstalled
    {
        get => _isRefreshingInstalled;
        private set => SetProperty(ref _isRefreshingInstalled, value);
    }

    /// <summary>Whether installed load-more is in flight.</summary>
    public bool IsLoadingMoreInstalled
    {
        get => _isLoadingMoreInstalled;
        private set => SetProperty(ref _isLoadingMoreInstalled, value);
    }

    /// <summary>Whether the installed list is empty.</summary>
    public bool IsInstalledEmpty
    {
        get => _isInstalledEmpty;
        private set => SetProperty(ref _isInstalledEmpty, value);
    }

    /// <summary>Whether installed pages remain.</summary>
    public bool InstalledHasMore
    {
        get => _installedHasMore;
        private set => SetProperty(ref _installedHasMore, value);
    }

    /// <summary>Whether a first registry page loaded.</summary>
    public bool HasLoadedRegistry
    {
        get => _hasLoadedRegistry;
        private set => SetProperty(ref _hasLoadedRegistry, value);
    }

    /// <summary>Whether registry loading is in flight.</summary>
    public bool IsLoadingRegistry
    {
        get => _isLoadingRegistry;
        private set => SetProperty(ref _isLoadingRegistry, value);
    }

    /// <summary>Whether the first registry page is loading.</summary>
    public bool IsInitialLoadingRegistry
    {
        get => _isInitialLoadingRegistry;
        private set => SetProperty(ref _isInitialLoadingRegistry, value);
    }

    /// <summary>Whether a loaded registry page is refreshing in place.</summary>
    public bool IsRefreshingRegistry
    {
        get => _isRefreshingRegistry;
        private set => SetProperty(ref _isRefreshingRegistry, value);
    }

    /// <summary>Whether registry load-more is in flight.</summary>
    public bool IsLoadingMoreRegistry
    {
        get => _isLoadingMoreRegistry;
        private set => SetProperty(ref _isLoadingMoreRegistry, value);
    }

    /// <summary>Whether the registry list is empty.</summary>
    public bool IsRegistryEmpty
    {
        get => _isRegistryEmpty;
        private set => SetProperty(ref _isRegistryEmpty, value);
    }

    /// <summary>Whether registry pages remain.</summary>
    public bool RegistryHasMore
    {
        get => _registryHasMore;
        private set => SetProperty(ref _registryHasMore, value);
    }

    /// <summary>Host trust mode.</summary>
    public string TrustMode
    {
        get => _trustMode;
        private set => SetProperty(ref _trustMode, value);
    }

    /// <summary>Writable modules root.</summary>
    public string ModulesRoot
    {
        get => _modulesRoot;
        private set => SetProperty(ref _modulesRoot, value);
    }

    /// <summary>Health availability text.</summary>
    public string HealthAvailable
    {
        get => _healthAvailable;
        private set => SetProperty(ref _healthAvailable, value);
    }

    /// <summary>Audit healthy text.</summary>
    public string AuditHealthy
    {
        get => _auditHealthy;
        private set => SetProperty(ref _auditHealthy, value);
    }

    /// <summary>Audit errors text.</summary>
    public string AuditErrors
    {
        get => _auditErrors;
        private set
        {
            if (SetProperty(ref _auditErrors, value))
                OnPropertyChanged(nameof(HasAuditErrors));
        }
    }

    /// <summary>Whether audit errors are present.</summary>
    public bool HasAuditErrors => !string.IsNullOrWhiteSpace(AuditErrors);

    /// <summary>Audit notes text.</summary>
    public string AuditNotes
    {
        get => _auditNotes;
        private set
        {
            if (SetProperty(ref _auditNotes, value))
                OnPropertyChanged(nameof(HasAuditNotes));
        }
    }

    /// <summary>Whether audit notes are present.</summary>
    public bool HasAuditNotes => !string.IsNullOrWhiteSpace(AuditNotes);

    /// <summary>Observed inventory timestamp.</summary>
    public string ObservedAt
    {
        get => _observedAt;
        private set => SetProperty(ref _observedAt, value);
    }

    /// <summary>Registry name.</summary>
    public string RegistryName
    {
        get => _registryName;
        private set => SetProperty(ref _registryName, value);
    }

    /// <summary>Registry source.</summary>
    public string RegistrySource
    {
        get => _registrySource;
        private set => SetProperty(ref _registrySource, value);
    }

    /// <summary>Registry issue timestamp.</summary>
    public string RegistryIssuedAt
    {
        get => _registryIssuedAt;
        private set => SetProperty(ref _registryIssuedAt, value);
    }

    /// <summary>Registry expiry timestamp.</summary>
    public string RegistryExpiresAt
    {
        get => _registryExpiresAt;
        private set => SetProperty(ref _registryExpiresAt, value);
    }

    /// <summary>Whether the registry cache is stale.</summary>
    public bool RegistryStale
    {
        get => _registryStale;
        private set => SetProperty(ref _registryStale, value);
    }

    /// <summary>Registry warning text.</summary>
    public string RegistryWarning
    {
        get => _registryWarning;
        private set
        {
            if (SetProperty(ref _registryWarning, value))
                OnPropertyChanged(nameof(HasRegistryWarning));
        }
    }

    /// <summary>Whether a registry warning is present.</summary>
    public bool HasRegistryWarning => !string.IsNullOrWhiteSpace(RegistryWarning);

    /// <summary>Hidden-for-platform offer count text.</summary>
    public string RegistryHiddenForPlatform
    {
        get => _registryHiddenForPlatform;
        private set => SetProperty(ref _registryHiddenForPlatform, value);
    }

    /// <summary>Selected module id.</summary>
    public string? SelectedModuleId
    {
        get => _selectedModuleId;
        private set => SetProperty(ref _selectedModuleId, value);
    }

    /// <summary>Selected module title.</summary>
    public string SelectedModuleTitle
    {
        get => _selectedModuleTitle;
        private set => SetProperty(ref _selectedModuleTitle, value);
    }

    /// <summary>Selected module version.</summary>
    public string SelectedModuleVersion
    {
        get => _selectedModuleVersion;
        private set => SetProperty(ref _selectedModuleVersion, value);
    }

    /// <summary>Selected module description.</summary>
    public string SelectedModuleDescription
    {
        get => _selectedModuleDescription;
        private set => SetProperty(ref _selectedModuleDescription, value);
    }

    /// <summary>Whether a module detail is selected.</summary>
    public bool HasSelectedModule
    {
        get => _hasSelectedModule;
        private set => SetProperty(ref _hasSelectedModule, value);
    }

    /// <summary>Full selected module projection with facts, badges and contributions.</summary>
    public ModuleInstalledItemViewModel? SelectedModuleDetails
    {
        get => _selectedModuleDetails;
        private set => SetProperty(ref _selectedModuleDetails, value);
    }

    /// <summary>Whether the detail pane should show the selection prompt.</summary>
    public bool IsDetailPlaceholder
    {
        get => _isDetailPlaceholder;
        private set => SetProperty(ref _isDetailPlaceholder, value);
    }

    /// <summary>Whether detail loading is in flight.</summary>
    public bool IsLoadingDetail
    {
        get => _isLoadingDetail;
        private set => SetProperty(ref _isLoadingDetail, value);
    }

    /// <summary>Selected audit summary.</summary>
    public string SelectedAuditSummary
    {
        get => _selectedAuditSummary;
        private set => SetProperty(ref _selectedAuditSummary, value);
    }

    /// <summary>Selected health state.</summary>
    public string SelectedHealthState
    {
        get => _selectedHealthState;
        private set => SetProperty(ref _selectedHealthState, value);
    }

    /// <summary>Selected health errors.</summary>
    public string SelectedHealthErrors
    {
        get => _selectedHealthErrors;
        private set => SetProperty(ref _selectedHealthErrors, value);
    }

    /// <summary>Show installed tab command.</summary>
    public AsyncRelayCommand ShowInstalledTabCommand { get; }

    /// <summary>Show registry tab command.</summary>
    public AsyncRelayCommand ShowRegistryTabCommand { get; }

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Load more installed command.</summary>
    public AsyncRelayCommand LoadMoreInstalledCommand { get; }

    /// <summary>Load more registry command.</summary>
    public AsyncRelayCommand LoadMoreRegistryCommand { get; }

    /// <summary>Requests a reviewed unsandboxed grant plan for the selected installed module.</summary>
    public RelayCommand RequestUnsandboxedGrantCommand { get; }

    /// <summary>Requests a reviewed unsandboxed revoke plan for the selected installed module.</summary>
    public RelayCommand RequestUnsandboxedRevokeCommand { get; }

    /// <summary>Switches tabs and ensures the pane loads.</summary>
    public async Task SelectTabAsync(ModulesTab tab)
    {
        try
        {
            await _core.SelectTabAsync(tab).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Refreshes the active pane.</summary>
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

    /// <summary>Loads the next installed page.</summary>
    public async Task LoadMoreInstalledAsync()
    {
        try
        {
            await _core.LoadMoreInstalledAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Loads the next registry page.</summary>
    public async Task LoadMoreRegistryAsync()
    {
        try
        {
            await _core.LoadMoreRegistryAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Selects one module for read-only detail.</summary>
    public async Task SelectModuleAsync(string moduleId)
    {
        try
        {
            await _core.SelectModuleAsync(moduleId).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Requests a reviewed unsandboxed grant plan for the selected installed module.</summary>
    public void RequestUnsandboxedGrant()
    {
        if (!CanRequestUnsandboxed || SelectedModuleId is not { } moduleId)
            return;
        _requestUnsandboxedGrant(moduleId);
    }

    /// <summary>Requests a reviewed unsandboxed revoke plan for the selected installed module.</summary>
    public void RequestUnsandboxedRevoke()
    {
        if (!CanRequestUnsandboxed || SelectedModuleId is not { } moduleId)
            return;
        _requestUnsandboxedRevoke(moduleId);
    }

    /// <summary>Retains the terminal unsandboxed outcome and redacted error for display. Called on
    /// the UI thread after the operation terminates, preserving durable revocation state even
    /// when the daemon reload failed.</summary>
    public void ShowUnsandboxedOutcome(ModuleUnsandboxedOutcome? outcome, ApiError? error)
    {
        LastUnsandboxedResult = new ModuleUnsandboxedResultViewModel(outcome, error);
    }

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        IsInstalledTab = _core.ActiveTab == ModulesTab.Installed;
        IsRegistryTab = _core.ActiveTab == ModulesTab.Registry;
        var unavailable = _core.MutationUnavailable;
        var missingDetail = unavailable.Details is not null
            && unavailable.Details.TryGetValue("missingApi", out var missingApi)
            ? " " + missingApi
            : string.Empty;
        ReadOnlyNotice = $"{unavailable.Code}: {unavailable.Message}{missingDetail}";

        var installedProjection = _core.InstalledProjection;
        var installedRows = new Dictionary<ModuleInstalledRow, ModuleInstalledItemViewModel>(
            ReferenceEqualityComparer.Instance);
        foreach (var row in installedProjection.Modules)
            installedRows[row] = new ModuleInstalledItemViewModel(row, SelectModule);
        InstalledModules = installedProjection.Modules
            .Select(row => installedRows[row])
            .ToArray();
        InstalledGroups = installedProjection.Groups
            .Select(group => new ModuleInstalledGroupViewModel(
                group,
                group.Modules.Select(row => installedRows[row]).ToArray()))
            .ToArray();

        var registryProjection = _core.RegistryProjection;
        var registryRows = new Dictionary<ModuleRegistryOfferRow, ModuleRegistryOfferViewModel>(
            ReferenceEqualityComparer.Instance);
        foreach (var row in registryProjection.Offers)
            registryRows[row] = new ModuleRegistryOfferViewModel(row);
        RegistryOffers = registryProjection.Offers
            .Select(row => registryRows[row])
            .ToArray();
        RegistryGroups = registryProjection.Groups
            .Select(group => new ModuleRegistryGroupViewModel(
                group,
                group.Offers.Select(row => registryRows[row]).ToArray()))
            .ToArray();

        Warnings = _core.Warnings;
        DuplicateIds = _core.DuplicateIds;
        BundledRoots = _core.BundledRoots;
        HasWarnings = Warnings.Count > 0;
        HasDuplicateIds = DuplicateIds.Count > 0;
        HasBundledRoots = BundledRoots.Count > 0;
        SelectedWarnings = _core.SelectedModuleWarnings;
        HasSelectedWarnings = SelectedWarnings.Count > 0;
        InstalledError = _errorFactory(_core.InstalledError);
        RegistryError = _errorFactory(_core.RegistryError);
        DetailError = _errorFactory(_core.DetailError);
        HasLoadedInstalled = _core.HasLoadedInstalled;
        IsLoadingInstalled = _core.IsLoadingInstalled;
        IsInitialLoadingInstalled = _core.IsLoadingInstalled && !_core.HasLoadedInstalled;
        IsRefreshingInstalled = _core.IsRefreshingInstalled;
        IsLoadingMoreInstalled = _core.IsLoadingMoreInstalled;
        IsInstalledEmpty = _core.IsInstalledEmpty;
        InstalledHasMore = _core.InstalledHasMore;
        HasLoadedRegistry = _core.HasLoadedRegistry;
        IsLoadingRegistry = _core.IsLoadingRegistry;
        IsInitialLoadingRegistry = _core.IsLoadingRegistry && !_core.HasLoadedRegistry;
        IsRefreshingRegistry = _core.IsRefreshingRegistry;
        IsLoadingMoreRegistry = _core.IsLoadingMoreRegistry;
        IsRegistryEmpty = _core.IsRegistryEmpty;
        RegistryHasMore = _core.RegistryHasMore;

        var inventory = _core.Inventory;
        TrustMode = _core.TrustMode ?? string.Empty;
        ModulesRoot = _core.ModulesRoot ?? string.Empty;
        HealthAvailable = _core.HealthAvailable ? "available" : "unavailable";
        AuditHealthy = inventory?.Audit.Healthy == true ? "healthy" : "issues";
        AuditErrors = string.Join("; ", inventory?.Audit.Errors ?? []);
        AuditNotes = string.Join("; ", inventory?.Audit.Notes ?? []);
        ObservedAt = Presentation.Timestamp(_core.ObservedAt);
        InventoryBadges = BuildInventoryBadges(inventory);

        RegistryName = _core.RegistryName ?? string.Empty;
        RegistrySource = _core.RegistrySource ?? string.Empty;
        RegistryIssuedAt = Presentation.Timestamp(_core.RegistryIssuedAt);
        RegistryExpiresAt = Presentation.Timestamp(_core.RegistryExpiresAt);
        RegistryStale = _core.RegistryStale;
        RegistryWarning = _core.RegistryWarning ?? string.Empty;
        RegistryHiddenForPlatform = _core.RegistryHiddenForPlatform.ToString(
            CultureInfo.InvariantCulture);
        RegistrySources = _core.RegistrySources
            .Select(source => new ModuleRegistrySourceViewModel(source))
            .ToArray();
        HasRegistrySources = RegistrySources.Count > 0;

        SelectedModuleId = _core.SelectedModuleId;
        var selected = _core.SelectedModule?.Module;
        HasSelectedModule = selected is not null;
        SelectedModuleTitle = selected?.Id ?? string.Empty;
        SelectedModuleVersion = selected?.Version ?? string.Empty;
        SelectedModuleDescription = selected is null
            ? string.Empty
            : $"{selected.Kind} · {selected.Origin} · signed={selected.Signed} · {selected.Verification}";
        IsLoadingDetail = _core.IsLoadingDetail;
        SelectedAuditSummary = _core.SelectedModuleAudit is { } audit
            ? (audit.Healthy ? "audit healthy" : "audit issues")
            : string.Empty;
        SelectedHealthState = selected?.Health?.State ?? string.Empty;
        SelectedHealthErrors = string.Join("; ", selected?.Health?.Errors ?? []);
        SelectedModuleDetails = _core.SelectedModuleRow is { } selectedRow
            ? new ModuleInstalledItemViewModel(selectedRow, SelectModule)
            : null;
        IsDetailPlaceholder = SelectedModuleDetails is null
            && !IsLoadingDetail
            && DetailError is null;
        RequestUnsandboxedGrantCommand.RaiseCanExecuteChanged();
        RequestUnsandboxedRevokeCommand.RaiseCanExecuteChanged();
        OnAllPropertiesChanged();
    }

    private static IReadOnlyList<ModuleBadgeViewModel> BuildInventoryBadges(
        ModuleInventorySummary? inventory)
    {
        if (inventory is null)
            return [new ModuleBadgeViewModel("Inventory not observed")];
        var badges = new List<ModuleBadgeViewModel>
        {
            new($"Trust: {(string.IsNullOrWhiteSpace(inventory.TrustMode) ? "unknown" : inventory.TrustMode)}"),
            new(inventory.Audit.Healthy ? "Audit healthy" : "Audit issues",
                Positive: inventory.Audit.Healthy,
                Error: !inventory.Audit.Healthy),
            new(inventory.HealthAvailable ? "Health available" : "Health unavailable",
                Positive: inventory.HealthAvailable),
            new($"Root: {(string.IsNullOrWhiteSpace(inventory.Root) ? "unspecified" : inventory.Root)}"),
            new($"Observed: {Presentation.Timestamp(inventory.ObservedAt)}"),
        };
        if (inventory.DuplicateIds.Count > 0)
            badges.Add(new ModuleBadgeViewModel($"Duplicate ids: {inventory.DuplicateIds.Count}", Error: true));
        if (inventory.Warnings.Count > 0)
            badges.Add(new ModuleBadgeViewModel($"Warnings: {inventory.Warnings.Count}", Warning: true));
        return badges;
    }

    private void SelectModule(string moduleId) => _ = SelectModuleAsync(moduleId);
}
