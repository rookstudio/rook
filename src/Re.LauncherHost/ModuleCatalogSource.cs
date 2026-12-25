using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>Read-only module catalog source bound to one loaded daemon generation. It projects
/// the already observed generation inventory, trust audit and optional live module health, and
/// verifies signed registry offers on demand. It never loads an assembly, starts a worker or
/// executes isolated module code for a query.</summary>
internal sealed class GenerationModuleCatalogSource : IModuleCatalogSource
{
    private readonly ProductPaths _paths;
    private readonly ModuleDeployment _deployment;
    private readonly ModuleServices _services;
    private readonly LauncherModuleSet _modules;
    private readonly ModuleCatalogSnapshot _catalog;
    private readonly ModuleRevocationList? _revocations;
    private readonly string? _revocationError;
    private readonly object _gate = new();
    private InventoryObservation? _inventory;
    private IReadOnlyList<ModuleTrustAuditResult>? _rootAudits;

    internal GenerationModuleCatalogSource(
        ProductPaths paths,
        ModuleDeployment deployment,
        ModuleServices services,
        LauncherModuleSet modules,
        ModuleCatalogSnapshot catalog,
        ModuleRevocationList? revocations,
        string? revocationError)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _revocations = revocations;
        _revocationError = revocationError;
    }

    /// <inheritdoc />
    public Task<ModuleCatalogObservation> ReadModulesAsync(
        bool includeHealth, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var observation = Inventory();
        var health = includeHealth
            ? _services.Find<ModuleHealthRegistry>()?.Snapshot()
                .ToDictionary(item => item.ModuleId, StringComparer.Ordinal)
            : null;
        var modules = observation.Inventory.Modules
            .Select(module => ToInfo(module, health) with { Maintenance = observation.Controls.GetValueOrDefault(module.Id) })
            .ToArray();
        var duplicateIds = observation.DuplicateIds.ToHashSet(StringComparer.Ordinal);
        var duplicateSurfaces = modules
            .Where(module => module.DesktopView is not null && !duplicateIds.Contains(module.Id))
            .GroupBy(module => module.DesktopView!.SurfaceId, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (duplicateIds.Count > 0 || duplicateSurfaces.Count > 0)
        {
            modules = modules
                .Select(module => module.DesktopView is { } view
                    && (duplicateIds.Contains(module.Id)
                        || duplicateSurfaces.Contains(view.SurfaceId))
                        ? module with { DesktopView = null }
                        : module)
                .ToArray();
        }
        var inventory = observation.Inventory;
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(inventory.Warning))
            warnings.Add(ApiRedaction.RedactText(inventory.Warning));
        foreach (var note in inventory.Audit.Notes)
        {
            if (!string.IsNullOrWhiteSpace(note))
                warnings.Add(ApiRedaction.RedactText(note));
        }
        return Task.FromResult(new ModuleCatalogObservation(
            modules,
            inventory.TrustMode,
            inventory.Root,
            inventory.BundledRoots.ToArray(),
            new ModuleAuditSummary(
                inventory.Audit.Healthy,
                inventory.Audit.Errors.Select(ApiRedaction.RedactText).ToArray(),
                inventory.Audit.Notes.Select(ApiRedaction.RedactText).ToArray(),
                inventory.Audit.Revocation,
                inventory.Audit.TrustStore,
                inventory.Audit.TrustStorePath,
                inventory.Audit.TrustRecords),
            warnings,
            observation.DuplicateIds,
            health is not null,
            inventory.ObservedAt));
    }

    /// <inheritdoc />
    public async Task<ModuleRegistryObservation> ReadRegistryAsync(
        bool refresh, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ModuleRegistryLoad load;
        try
        {
            load = await new ModuleRegistryLoader(_deployment, _services)
                .LoadAsync(null, refresh, ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw RegistryUnavailable(
                "The module registry could not be loaded.",
                exception.Message);
        }
        if (load.Registry is null)
        {
            throw RegistryUnavailable(
                "The module registry could not be loaded.",
                $"{load.Source}: {load.Error ?? "the registry source returned no document."}");
        }

        var registry = load.Registry;
        var installed = InstalledVersions();
        var allOffers = registry.Document.Modules ?? [];
        var offers = ModuleRegistry.CatalogReleases(allOffers, out var hiddenForPlatform)
            .Select(group =>
            {
                var releases = group.ToArray();
                var approved = _deployment.OfficialAddons?.FindEntry(releases[0].Id);
                bool Eligible(ModuleRegistryEntry release) => registry.IsSigned(release)
                    && (approved is null || approved.Version == release.Version);
                var entry = releases.FirstOrDefault(Eligible) ?? releases[0];
                return ToOffer(registry, entry, installed) with
                {
                    Versions = releases.Where(Eligible)
                        .Select(release => release.Version).Distinct(StringComparer.Ordinal).ToArray(),
                };
            })
            .OrderBy(offer => offer.Kind == ModuleKinds.Game ? 0 : 1)
            .ThenBy(offer => offer.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(offer => offer.Id, StringComparer.Ordinal)
            .ToArray();
        var sources = registry.Sources
            .Select(source => new ModuleRegistrySourceInfo(
                source.Name,
                source.Source,
                source.Stale,
                source.Warning is null ? null : ApiRedaction.RedactText(source.Warning)))
            .ToArray();
        return new ModuleRegistryObservation(
            load.Source,
            registry.Document.Name,
            registry.Document.IssuedAt,
            registry.Document.ExpiresAt,
            registry.Stale,
            load.Warning is null ? null : ApiRedaction.RedactText(load.Warning),
            offers,
            sources,
            hiddenForPlatform);
    }

    // A generation can still receive its first read while the next one is being
    // prepared. Pin the old inventory before touching disk, not on every startup.
    internal void CaptureInventory() => Inventory();

    private InventoryObservation Inventory()
    {
        var existing = Volatile.Read(ref _inventory);
        if (existing is not null)
            return existing;
        lock (_gate)
        {
            existing = _inventory;
            if (existing is not null)
                return existing;
            try
            {
                var audits = RootAuditsLocked();
                var duplicateIds = audits
                    .SelectMany(audit => audit.Modules)
                    .GroupBy(module => module.Id, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray();
                var snapshot = ModuleInventoryProjection.Build(
                    _paths, _deployment, _modules, _catalog, _revocations, _revocationError);
                var packages = new ModulePackageState(_deployment, audits);
                var management = new ModuleManagementOperations(_deployment, _services);
                var controls = new Dictionary<string, ModuleMaintenance>(StringComparer.Ordinal);
                var rows = snapshot.Modules.ToDictionary(row => row.Id, StringComparer.Ordinal);
                foreach (var (id, entry) in packages.Managed)
                {
                    var active = rows.ContainsKey(id);
                    var backup = management.Retained(id);
                    controls[id] = packages.Describe(id, active, backup?.Version != entry.Version ? backup?.Version : null);
                    // Inactive packages can be managed, never used to publish game or desktop contributions.
                    if (!active)
                        rows.Add(id, new ModuleInventoryModule(id, entry.Version, entry.Entry, entry.Assembly,
                            entry.Directory, entry.Kind, entry.Distribution, entry.Execution, snapshot.Root,
                            "user", entry.Verification == ModuleVerification.Signed,
                            entry.Verification.ToString().ToLowerInvariant(), entry.Permissions, entry.Settings, [], []));
                }
                existing = new InventoryObservation(snapshot with
                {
                    Modules = rows.Values.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray(),
                }, duplicateIds, controls);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                and not OperationCanceledException)
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.CatalogUnavailable,
                    "The installed module inventory could not be observed for the current catalog.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["reason"] = ApiRedaction.RedactText(exception.Message),
                    }));
            }
            Volatile.Write(ref _inventory, existing);
            return existing;
        }
    }

    private IReadOnlyList<ModuleTrustAuditResult> RootAudits()
    {
        var existing = Volatile.Read(ref _rootAudits);
        if (existing is not null)
            return existing;
        lock (_gate)
        {
            return RootAuditsLocked();
        }
    }

    private IReadOnlyList<ModuleTrustAuditResult> RootAuditsLocked()
    {
        var existing = _rootAudits;
        if (existing is not null)
            return existing;
        var audits = _deployment.LoadRoots
            .Select(root => ModuleTrustAudit.Inspect(root, _deployment.TrustPolicy))
            .ToArray();
        Volatile.Write(ref _rootAudits, audits);
        return audits;
    }

    private Dictionary<string, string> InstalledVersions()
    {
        IReadOnlyList<ModuleTrustAuditResult> audits;
        try
        {
            audits = RootAudits();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or NotSupportedException)
        {
            throw RegistryUnavailable(
                "The installed module versions could not be inspected for the registry comparison.",
                exception.Message);
        }
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var audit in audits)
        {
            foreach (var module in audit.Modules)
                versions.TryAdd(module.Id, module.Version);
        }
        return versions;
    }

    private static ModuleInfo ToInfo(
        ModuleInventoryModule module,
        IReadOnlyDictionary<string, ModuleHealth>? health)
    {
        ModuleHealthState? state = null;
        if (health is not null && health.TryGetValue(module.Id, out var observed))
        {
            state = new ModuleHealthState(
                observed.ModuleId,
                observed.State,
                observed.Errors.Select(ApiRedaction.RedactText).ToArray(),
                new Dictionary<string, string>(observed.Plugins, StringComparer.Ordinal));
        }
        return new ModuleInfo(
            module.Id,
            module.Version,
            module.Kind,
            module.Distribution,
            module.Execution,
            module.Origin,
            module.Root,
            module.Directory,
            module.Entry,
            module.Assembly,
            module.Signed,
            module.Verification,
            module.Permissions.ToArray(),
            module.Settings.ToArray(),
            module.Capabilities.ToArray(),
            module.Games.ToArray(),
            state)
        {
            DesktopView = module.DesktopCompanion is { } desktop
                ? new DesktopViewOffer(
                    desktop.SurfaceId,
                    desktop.Entry,
                    desktop.Assembly,
                    desktop.Files,
                    desktop.Signer)
                : null,
        };
    }

    private static ModuleOffer ToOffer(
        ModuleRegistry registry,
        ModuleRegistryEntry entry,
        IReadOnlyDictionary<string, string> installed)
    {
        installed.TryGetValue(entry.Id, out var installedVersion);
        return new ModuleOffer(
            entry.Id,
            entry.Version,
            entry.Kind,
            entry.DisplayName,
            entry.Summary,
            entry.Optional,
            entry.Default,
            entry.Group,
            entry.Tags?.ToArray() ?? [],
            entry.Platforms?.ToArray() ?? [],
            (entry.Dependencies ?? [])
                .Select(dependency => new ModuleOfferDependency(dependency.Id, dependency.Range))
                .ToArray(),
            registry.ResolvePackageUrl(entry),
            entry.Package.Sha256,
            entry.License,
            entry.Homepage,
            entry.Source,
            installedVersion is not null,
            installedVersion,
            installedVersion is not null && IsNewer(entry.Version, installedVersion))
        {
            Triggers = entry.Triggers?.ToArray() ?? [],
        };
    }

    private static bool IsNewer(string offered, string installed) =>
        ModuleVersion.TryParse(installed, out var installedVersion, out _)
        && ModuleVersion.TryParse(offered, out var offeredVersion, out _)
        && offeredVersion.CompareTo(installedVersion) > 0;

    private static ApiException RegistryUnavailable(string message, string? reason)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(reason))
            details["reason"] = ApiRedaction.RedactText(reason);
        return new ApiException(new ApiError(
            ModuleErrorCodes.RegistryUnavailable,
            message,
            details));
    }

    private sealed record InventoryObservation(
        ModuleInventorySnapshot Inventory,
        IReadOnlyList<string> DuplicateIds,
        IReadOnlyDictionary<string, ModuleMaintenance> Controls);
}
