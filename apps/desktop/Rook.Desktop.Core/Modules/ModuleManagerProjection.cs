using Re.Product.Api;

namespace Rook.Desktop.Core.Modules;

/// <summary>Deterministic installed-module group derived from installed location evidence
/// (origin and bundled roots) first, with the typed distribution field only as a fallback.
/// Bundled modules ship with the launcher (default-on); registry modules were installed from
/// the verified registry or a user module root.</summary>
public enum ModuleInstallGroup
{
    /// <summary>Bundled/default-on module shipped beside the launcher.</summary>
    Bundled,

    /// <summary>Module installed from the registry or a user module root.</summary>
    Registry,
}

/// <summary>Deterministic section assigned to one registry offer. Default, Optional and Group
/// flags remain visible on the offer row; this section chooses the offer's single matrix
/// group.</summary>
public enum ModuleOfferSection
{
    /// <summary>Offer flagged Default by the signed registry.</summary>
    Default,

    /// <summary>Offer with a non-empty group that is not flagged Default.</summary>
    Group,

    /// <summary>Offer flagged Optional with no group and not flagged Default.</summary>
    Optional,

    /// <summary>Offer with none of the Default, Optional or group metadata.</summary>
    Available,
}

/// <summary>One declarative game contribution projected from an installed module manifest.
/// It is evidence only and never grants permissions or starts a game.</summary>
public sealed record ModuleGameSummary(
    string Id,
    string Name,
    IReadOnlyDictionary<string, string>? StoreIds,
    string? Executable,
    IReadOnlyList<string>? Roots,
    IReadOnlyList<string>? Tools);

/// <summary>One installed module projected with its deterministic group, status flags and
/// declarative contributions. The projection is derived from the loaded inventory page and never
/// grants permissions or executes module code.</summary>
public sealed record ModuleInstalledRow(
    ModuleInfo Module,
    ModuleInstallGroup Group,
    bool IsDuplicate,
    bool IsSelected,
    bool AuditObserved,
    bool AuditHealthy,
    IReadOnlyList<ModuleGameSummary> Games,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Permissions)
{
    /// <summary>Module id.</summary>
    public string Id => Module.Id;

    /// <summary>Module version.</summary>
    public string Version => Module.Version;

    /// <summary>Module kind token.</summary>
    public string Kind => Module.Kind;

    /// <summary>Typed distribution token (<c>bundled</c> or <c>registry</c>).</summary>
    public string Distribution => Module.Distribution;

    /// <summary>Module origin reported by the host.</summary>
    public string Origin => Module.Origin;

    /// <summary>Load root that supplied the module.</summary>
    public string Root => Module.Root;

    /// <summary>Execution mode token.</summary>
    public string Execution => Module.Execution;

    /// <summary>Whether the module carries a declared signature.</summary>
    public bool Signed => Module.Signed;

    /// <summary>Verification observation reported by the host.</summary>
    public string Verification => Module.Verification;

    /// <summary>Whether the module belongs to the bundled/default-on group.</summary>
    public bool IsBundled => Group == ModuleInstallGroup.Bundled;

    /// <summary>Whether the module belongs to the registry/user-installed group.</summary>
    public bool IsRegistryInstalled => Group == ModuleInstallGroup.Registry;

    /// <summary>Whether the host reported process-local health observation for this module.</summary>
    public bool HasHealth => Module.Health is not null;

    /// <summary>Observed module health state token.</summary>
    public string HealthState => Module.Health?.State ?? string.Empty;

    /// <summary>Observed module health errors.</summary>
    public IReadOnlyList<string> HealthErrors => Module.Health?.Errors ?? [];

    /// <summary>Whether the observed health state carries errors.</summary>
    public bool HasHealthErrors => Module.Health?.Errors is { Count: > 0 };

    /// <summary>Whether the inventory audit observation reported issues.</summary>
    public bool HasAuditIssues => AuditObserved && !AuditHealthy;

    /// <summary>Whether the module declares at least one game contribution.</summary>
    public bool HasGames => Games.Count > 0;

    /// <summary>Whether the module declares at least one capability.</summary>
    public bool HasCapabilities => Capabilities.Count > 0;

    /// <summary>Whether the module declares at least one deployment setting.</summary>
    public bool HasSettings => Settings.Count > 0;

    /// <summary>Whether the module declares at least one permission request.</summary>
    public bool HasPermissions => Permissions.Count > 0;
}

/// <summary>One deterministic installed-module group in matrix order.</summary>
public sealed record ModuleInstalledGroup(
    ModuleInstallGroup Group,
    IReadOnlyList<ModuleInstalledRow> Modules)
{
    /// <summary>Number of modules in this group.</summary>
    public int Count => Modules.Count;

    /// <summary>Whether this group contains at least one module.</summary>
    public bool HasModules => Modules.Count > 0;
}

/// <summary>Toolkit-neutral installed inventory projection for the module manager matrix. It
/// keeps the loaded module order inside each fixed group and exposes duplicate, audit and warning
/// facts without changing paging or selection state.</summary>
public sealed record ModuleInstalledProjection(
    IReadOnlyList<ModuleInstalledRow> Modules,
    IReadOnlyList<ModuleInstalledGroup> Groups,
    int BundledCount,
    int RegistryCount,
    bool AuditObserved,
    bool AuditHealthy,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> DuplicateIds)
{
    /// <summary>Total number of installed modules in the loaded pages.</summary>
    public int Count => Modules.Count;

    /// <summary>Whether at least one installed module is loaded.</summary>
    public bool HasModules => Modules.Count > 0;

    /// <summary>Whether the inventory carries catalog warnings.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Whether the inventory reported duplicate module ids.</summary>
    public bool HasDuplicates => DuplicateIds.Count > 0;

    /// <summary>Whether the inventory audit observed issues.</summary>
    public bool HasAuditIssues => AuditObserved && !AuditHealthy;
}

/// <summary>One verified registry offer projected with its section, flags and offer facts.</summary>
public sealed record ModuleRegistryOfferRow(
    ModuleOffer Offer,
    ModuleOfferSection Section,
    bool IsDefault,
    bool IsOptional,
    string? Group,
    IReadOnlyList<ModuleOfferDependency> Dependencies,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Triggers)
{
    /// <summary>Offer id.</summary>
    public string Id => Offer.Id;

    /// <summary>Offered version.</summary>
    public string Version => Offer.Version;

    /// <summary>Offered module kind token.</summary>
    public string Kind => Offer.Kind;

    /// <summary>Offer display name.</summary>
    public string DisplayName => Offer.DisplayName;

    /// <summary>Offer summary text.</summary>
    public string Summary => Offer.Summary;

    /// <summary>Whether the module is installed.</summary>
    public bool Installed => Offer.Installed;

    /// <summary>Installed version when the offer is installed.</summary>
    public string? InstalledVersion => Offer.InstalledVersion;

    /// <summary>Whether a newer version is available over the installed version.</summary>
    public bool UpdateAvailable => Offer.UpdateAvailable;

    /// <summary>Registry source that supplied the offer.</summary>
    public string? Source => Offer.Source;

    /// <summary>Optional license text supplied by the registry.</summary>
    public string? License => Offer.License;

    /// <summary>Optional homepage URL supplied by the registry.</summary>
    public string? Homepage => Offer.Homepage;

    /// <summary>Whether the offer carries a non-empty group label.</summary>
    public bool HasGroup => !string.IsNullOrWhiteSpace(Group);

    /// <summary>Whether the offer declares dependencies.</summary>
    public bool HasDependencies => Dependencies.Count > 0;

    /// <summary>Whether the offer declares platform restrictions.</summary>
    public bool HasPlatforms => Platforms.Count > 0;

    /// <summary>Whether the offer declares tags.</summary>
    public bool HasTags => Tags.Count > 0;

    /// <summary>Whether the offer declares discovery trigger suggestions.</summary>
    public bool HasTriggers => Triggers.Count > 0;
}

/// <summary>One deterministic registry matrix group in display order.</summary>
public sealed record ModuleRegistryGroup(
    string Key,
    ModuleOfferSection Section,
    string? GroupName,
    IReadOnlyList<ModuleRegistryOfferRow> Offers)
{
    /// <summary>Number of offers in this group.</summary>
    public int Count => Offers.Count;

    /// <summary>Whether this group contains at least one offer.</summary>
    public bool HasOffers => Offers.Count > 0;
}

/// <summary>Toolkit-neutral registry projection for the module manager matrix. Offers keep their
/// loaded page order inside each deterministic group and expose Default, Optional, group,
/// dependency, platform, installed and update facts without installing or updating anything.</summary>
public sealed record ModuleRegistryProjection(
    IReadOnlyList<ModuleRegistryOfferRow> Offers,
    IReadOnlyList<ModuleRegistryGroup> Groups,
    int InstalledCount,
    int UpdateAvailableCount,
    int DefaultCount,
    int OptionalCount)
{
    /// <summary>Total number of loaded registry offers.</summary>
    public int Count => Offers.Count;

    /// <summary>Whether at least one registry offer is loaded.</summary>
    public bool HasOffers => Offers.Count > 0;

    /// <summary>Whether at least one offer is installed.</summary>
    public bool HasInstalled => InstalledCount > 0;

    /// <summary>Whether at least one offer has an update available.</summary>
    public bool HasUpdates => UpdateAvailableCount > 0;

    /// <summary>Whether at least one offer is flagged Default.</summary>
    public bool HasDefaults => DefaultCount > 0;

    /// <summary>Whether at least one offer is flagged Optional.</summary>
    public bool HasOptionals => OptionalCount > 0;
}

/// <summary>Pure deterministic projections from the typed installed inventory and registry pages
/// to a toolkit-neutral module manager matrix. They never query, mutate or execute a module.</summary>
public static class ModuleManagerProjection
{
    /// <summary>Typed distribution token for modules bundled with the launcher.</summary>
    public const string BundledDistribution = "bundled";

    /// <summary>Typed distribution token for modules installed from a registry.</summary>
    public const string RegistryDistribution = "registry";

    /// <summary>Classifies one installed module as bundled/default-on or registry/user-installed.
    /// Installed location evidence wins: a <c>bundled</c> origin or a root under the inventory's
    /// bundled roots is Bundled; a <c>user</c> origin is Registry. The typed distribution token
    /// is consulted only when origin and root evidence are absent or unknown, and unknown
    /// evidence fails closed to Registry.</summary>
    public static ModuleInstallGroup ClassifyInstalledGroup(
        ModuleInfo module,
        ModuleInventorySummary? inventory = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (string.Equals(module.Origin, "bundled", StringComparison.OrdinalIgnoreCase))
            return ModuleInstallGroup.Bundled;
        if (IsBundledRoot(module, inventory))
            return ModuleInstallGroup.Bundled;
        if (string.Equals(module.Origin, "user", StringComparison.OrdinalIgnoreCase))
            return ModuleInstallGroup.Registry;
        if (string.Equals(module.Distribution, BundledDistribution, StringComparison.OrdinalIgnoreCase))
            return ModuleInstallGroup.Bundled;
        if (string.Equals(module.Distribution, RegistryDistribution, StringComparison.OrdinalIgnoreCase))
            return ModuleInstallGroup.Registry;
        return ModuleInstallGroup.Registry;
    }

    private static bool IsBundledRoot(ModuleInfo module, ModuleInventorySummary? inventory)
    {
        if (inventory is null || string.IsNullOrWhiteSpace(module.Root))
            return false;
        foreach (var root in inventory.BundledRoots)
        {
            if (!string.IsNullOrWhiteSpace(root)
                && string.Equals(root, module.Root, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Projects loaded installed pages into deterministic Bundled and Registry groups
    /// while preserving loaded order inside each group and in the flat module list.</summary>
    public static ModuleInstalledProjection ProjectInstalled(
        IReadOnlyList<ModuleInfo> modules,
        ModuleInventorySummary? inventory,
        string? selectedModuleId = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var duplicateIds = inventory?.DuplicateIds ?? [];
        var duplicates = duplicateIds.Count == 0
            ? null
            : new HashSet<string>(duplicateIds, StringComparer.Ordinal);
        var auditObserved = inventory is not null;
        var auditHealthy = inventory?.Audit.Healthy ?? false;
        var rows = new List<ModuleInstalledRow>(modules.Count);
        var bundled = new List<ModuleInstalledRow>();
        var registry = new List<ModuleInstalledRow>();
        foreach (var module in modules)
        {
            var selected = selectedModuleId is not null
                && string.Equals(module.Id, selectedModuleId, StringComparison.Ordinal);
            var row = ProjectRow(module, inventory, duplicates, auditObserved, auditHealthy, selected);
            rows.Add(row);
            if (row.Group == ModuleInstallGroup.Bundled)
                bundled.Add(row);
            else
                registry.Add(row);
        }
        var groups = new ModuleInstalledGroup[]
        {
            new(ModuleInstallGroup.Bundled, bundled),
            new(ModuleInstallGroup.Registry, registry),
        };
        return new ModuleInstalledProjection(
            rows,
            groups,
            bundled.Count,
            registry.Count,
            auditObserved,
            auditHealthy,
            inventory?.Warnings ?? [],
            duplicateIds);
    }

    /// <summary>Projects one installed module with the supplied inventory duplicate and audit
    /// context. Used for selected module detail projections without reloading the list.</summary>
    public static ModuleInstalledRow ProjectInstalledModule(
        ModuleInfo module,
        ModuleInventorySummary? inventory,
        bool selected = false)
    {
        ArgumentNullException.ThrowIfNull(module);
        var duplicates = inventory?.DuplicateIds is { Count: > 0 } duplicateIds
            ? new HashSet<string>(duplicateIds, StringComparer.Ordinal)
            : null;
        return ProjectRow(
            module,
            inventory,
            duplicates,
            inventory is not null,
            inventory?.Audit.Healthy ?? false,
            selected);
    }

    /// <summary>Projects loaded registry offers into deterministic Default, named-group, Optional
    /// and Available sections. Flags remain available on each row even when the section precedence
    /// places an offer in an earlier group.</summary>
    public static ModuleRegistryProjection ProjectRegistry(IReadOnlyList<ModuleOffer> offers)
    {
        ArgumentNullException.ThrowIfNull(offers);
        var rows = new List<ModuleRegistryOfferRow>(offers.Count);
        var defaults = new List<ModuleRegistryOfferRow>();
        var named = new Dictionary<string, List<ModuleRegistryOfferRow>>(StringComparer.Ordinal);
        var optional = new List<ModuleRegistryOfferRow>();
        var available = new List<ModuleRegistryOfferRow>();
        var installedCount = 0;
        var updateCount = 0;
        var defaultCount = 0;
        var optionalCount = 0;
        foreach (var offer in offers)
        {
            var groupName = string.IsNullOrWhiteSpace(offer.Group) ? null : offer.Group.Trim();
            var section = offer.Default
                ? ModuleOfferSection.Default
                : groupName is not null
                    ? ModuleOfferSection.Group
                    : offer.Optional
                        ? ModuleOfferSection.Optional
                        : ModuleOfferSection.Available;
            var row = new ModuleRegistryOfferRow(
                offer,
                section,
                offer.Default,
                offer.Optional,
                groupName,
                offer.Dependencies,
                offer.Platforms,
                offer.Tags,
                offer.Triggers ?? []);
            rows.Add(row);
            if (offer.Installed)
                installedCount++;
            if (offer.UpdateAvailable)
                updateCount++;
            if (offer.Default)
                defaultCount++;
            if (offer.Optional)
                optionalCount++;
            switch (section)
            {
                case ModuleOfferSection.Default:
                    defaults.Add(row);
                    break;
                case ModuleOfferSection.Group:
                    if (!named.TryGetValue(groupName!, out var groupRows))
                    {
                        groupRows = [];
                        named.Add(groupName!, groupRows);
                    }
                    groupRows.Add(row);
                    break;
                case ModuleOfferSection.Optional:
                    optional.Add(row);
                    break;
                default:
                    available.Add(row);
                    break;
            }
        }
        var groups = new List<ModuleRegistryGroup>();
        if (defaults.Count > 0)
            groups.Add(new("default", ModuleOfferSection.Default, null, defaults));
        foreach (var pair in named.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            groups.Add(new("group:" + pair.Key, ModuleOfferSection.Group, pair.Key, pair.Value));
        if (optional.Count > 0)
            groups.Add(new("optional", ModuleOfferSection.Optional, null, optional));
        if (available.Count > 0)
            groups.Add(new("available", ModuleOfferSection.Available, null, available));
        return new ModuleRegistryProjection(
            rows,
            groups,
            installedCount,
            updateCount,
            defaultCount,
            optionalCount);
    }

    private static ModuleInstalledRow ProjectRow(
        ModuleInfo module,
        ModuleInventorySummary? inventory,
        HashSet<string>? duplicates,
        bool auditObserved,
        bool auditHealthy,
        bool selected)
    {
        var games = new List<ModuleGameSummary>(module.Games.Count);
        foreach (var game in module.Games)
        {
            games.Add(new ModuleGameSummary(
                game.Id,
                game.Name,
                game.StoreIds,
                game.Executable,
                game.Roots,
                game.Tools));
        }
        return new ModuleInstalledRow(
            module,
            ClassifyInstalledGroup(module, inventory),
            duplicates?.Contains(module.Id) == true,
            selected,
            auditObserved,
            auditHealthy,
            games,
            module.Capabilities,
            module.Settings,
            module.Permissions);
    }
}
