using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Modules;

/// <summary>Which read-only pane of the modules surface is currently active.</summary>
public enum ModulesTab
{
    /// <summary>The installed module inventory with a selected module detail.</summary>
    Installed,

    /// <summary>The verified signed registry offers.</summary>
    Registry,
}

/// <summary>Per-module unsandboxed action requested by a surface. It carries only the exact
/// module id; planning, consent and mutation remain in the plan-first action and host API.</summary>
public enum ModuleUnsandboxedAction
{
    /// <summary>Plan and grant unsandboxed in-process execution for the module.</summary>
    Grant,

    /// <summary>Plan and revoke an existing unsandboxed grant for the module.</summary>
    Revoke,
}

/// <summary>Request raised by the modules surface to open a reviewed unsandboxed plan for one
/// installed module id. Raising it performs no API call and never mutates anything.</summary>
public sealed record ModuleUnsandboxedRequest(string ModuleId, ModuleUnsandboxedAction Action);

/// <summary>Typed metadata observed with the installed module inventory page currently displayed.
/// It is a projection of the host <see cref="ModulesPage"/> records and never grants trust or
/// permissions by itself.</summary>
public sealed record ModuleInventorySummary(
    string TrustMode,
    string Root,
    IReadOnlyList<string> BundledRoots,
    ModuleAuditSummary Audit,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> DuplicateIds,
    bool HealthAvailable,
    DateTimeOffset ObservedAt);

/// <summary>Typed metadata observed with the module registry page currently displayed. Offers,
/// registry sources and staleness are kept exactly as the typed API returned them.</summary>
public sealed record ModuleRegistrySummary(
    string Source,
    string Name,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale,
    string? Warning,
    IReadOnlyList<ModuleRegistrySourceInfo> Sources,
    int HiddenForPlatform);

/// <summary>Toolkit-neutral read-only surface over the typed module inventory, detail and registry
/// queries. It composes paged feeds and the stamp-aware query cache, captures the host trust,
/// audit, health and registry metadata for the displayed pages, and reloads after catalog/resync
/// invalidations without ever loading or executing module code.</summary>
public sealed class ModulesViewModel : ObservableObject, IDisposable
{
    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly QueryCache? _cache;
    private readonly PagedFeed<ModuleInfo> _installedFeed;
    private readonly PagedFeed<ModuleOffer> _registryFeed;
    private readonly object _gate = new();
    private readonly AsyncLocal<bool?> _registryRefreshHint = new();
    private object? _appliedInventoryTag;
    private object? _appliedRegistryTag;
    private StateStamp? _inventoryStamp;
    private StateStamp? _registryStamp;
    private ModulesTab _activeTab = ModulesTab.Installed;
    private bool _hasLoadedInstalled;
    private bool _hasLoadedRegistry;
    private ModuleInventorySummary? _inventory;
    private ModuleRegistrySummary? _registry;
    private bool _registrySequenceRefresh;
    private string? _selectedModuleId;
    private ModuleDetail? _detail;
    private StateStamp? _detailStamp;
    private PresentedError? _detailError;
    private bool _isLoadingDetail;
    private long _detailGeneration;
    private long _lastDetailResetVersion;
    private CancellationTokenSource? _detailCts;
    private bool _disposed;

    /// <summary>Creates the modules surface over the typed application API and optional shared
    /// state coordinator. Supplying the coordinator binds paged cursors to the host stamp and
    /// triggers first-page reloads after matching domain or catalog/resync events.</summary>
    public ModulesViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null,
        int pageSize = 50)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (pageSize < 1)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        _api = api;
        _state = state;
        _lastDetailResetVersion = state?.ResetVersion ?? -1;
        if (state is not null)
            _cache = new QueryCache(state);
        _installedFeed = new PagedFeed<ModuleInfo>(
            LoadInstalledPageAsync,
            keySelector: module => module.Id,
            pageSize: pageSize,
            state: state,
            descriptor: new QueryDescriptor(
                new QueryKey("modules", "installed"),
                ["modules"]));
        _registryFeed = new PagedFeed<ModuleOffer>(
            LoadRegistryPageAsync,
            keySelector: offer => offer.Id,
            pageSize: pageSize,
            state: state,
            descriptor: new QueryDescriptor(
                new QueryKey("modules", "registry"),
                ["modules"]));
        _installedFeed.Changed += OnInstalledChanged;
        _registryFeed.Changed += OnRegistryChanged;
        _registryFeed.Invalidated += OnRegistryInvalidated;
        if (state is not null)
        {
            state.CatalogChanged += OnDetailCatalogChanged;
            state.ResyncRequired += OnDetailResyncRequired;
            state.DomainInvalidated += OnDetailDomainInvalidated;
            state.StampChanged += OnDetailStampChanged;
        }
    }

    /// <summary>Raised after any observable modules surface state changes.</summary>
    public event Action? Changed;

    /// <summary>Raised when a surface asks to open a reviewed unsandboxed grant or revoke plan for
    /// one installed module id. It never performs a host call itself.</summary>
    public event Action<ModuleUnsandboxedRequest>? UnsandboxedRequested;

    /// <summary>Active read-only pane.</summary>
    public ModulesTab ActiveTab
    {
        get { lock (_gate) return _activeTab; }
    }

    /// <summary>Whether generic module manager mutations (install, update, remove and rollback
    /// controls) are available. False: those generic controls remain absent while per-module
    /// unsandboxed grant/revoke use the separate plan-first action surface.</summary>
    public bool CanMutate => false;

    /// <summary>Whether per-module unsandboxed grant/revoke planning is available through the
    /// typed <see cref="IModulesApi"/> unsandboxed plan API.</summary>
    public bool CanManageUnsandboxed => true;

    /// <summary>Typed refusal naming the missing generic module mutation API. A surface must show
    /// this diagnostic instead of invoking a CLI or reflection fallback; per-module unsandboxed
    /// grant/revoke remain distinct reviewed plan actions.</summary>
    public ApiError MutationUnavailable => DesktopActionSeams.ModuleMutationUnavailable();

    /// <summary>Accumulated deduplicated installed modules in page order.</summary>
    public IReadOnlyList<ModuleInfo> InstalledModules => _installedFeed.Items;

    /// <summary>Deterministic read-only projection of the loaded installed modules: bundled vs
    /// registry grouping, duplicate/audit/health/trust flags and declared contribution facts.
    /// The projection is derived on demand from already loaded pages and never starts a query or
    /// mutation.</summary>
    public ModuleInstalledProjection InstalledProjection
    {
        get
        {
            lock (_gate)
            {
                var modules = _installedFeed.Items;
                var inventory = _inventory;
                var selected = _selectedModuleId;
                return ModuleManagerProjection.ProjectInstalled(modules, inventory, selected);
            }
        }
    }

    /// <summary>Metadata observed with the displayed installed inventory page, or null before the
    /// first page or after invalidation cleared it.</summary>
    public ModuleInventorySummary? Inventory
    {
        get { lock (_gate) return _inventory; }
    }

    /// <summary>Host trust mode observed with the installed inventory.</summary>
    public string? TrustMode => Inventory?.TrustMode;

    /// <summary>Installed module root observed with the inventory.</summary>
    public string? ModulesRoot => Inventory?.Root;

    /// <summary>Bundled module roots observed with the inventory.</summary>
    public IReadOnlyList<string> BundledRoots => Inventory?.BundledRoots ?? [];

    /// <summary>Trust and catalog audit observation for the installed inventory.</summary>
    public ModuleAuditSummary? Audit => Inventory?.Audit;

    /// <summary>Catalog warnings observed with the installed inventory.</summary>
    public IReadOnlyList<string> Warnings => Inventory?.Warnings ?? [];

    /// <summary>Duplicate installed module ids that lookups refuse fail-closed.</summary>
    public IReadOnlyList<string> DuplicateIds => Inventory?.DuplicateIds ?? [];

    /// <summary>Whether the host observed process-local module health for the inventory.</summary>
    public bool HealthAvailable => Inventory?.HealthAvailable ?? false;

    /// <summary>Time the installed inventory was observed, or null before load.</summary>
    public DateTimeOffset? ObservedAt => Inventory?.ObservedAt;

    /// <summary>Installed inventory page stamp, or null before load or during invalidation.</summary>
    public StateStamp? InstalledStamp => _installedFeed.Stamp;

    /// <summary>Opaque cursor for the next installed modules page, when one exists.</summary>
    public string? InstalledNextCursor => _installedFeed.NextCursor;

    /// <summary>Whether another installed modules page can be requested.</summary>
    public bool InstalledHasMore => _installedFeed.HasMore;

    /// <summary>Whether the installed inventory first page is currently loading.</summary>
    public bool IsLoadingInstalled => _installedFeed.IsLoading;

    /// <summary>Whether an additional installed modules page is currently loading.</summary>
    public bool IsLoadingMoreInstalled => _installedFeed.IsLoadingMore;

    /// <summary>Whether a loaded installed inventory is being refreshed in place.</summary>
    public bool IsRefreshingInstalled
    {
        get
        {
            lock (_gate)
                return _hasLoadedInstalled && _installedFeed.IsLoading;
        }
    }

    /// <summary>Whether an installed inventory page has been committed for the current stamp.</summary>
    public bool HasLoadedInstalled
    {
        get { lock (_gate) return _hasLoadedInstalled; }
    }

    /// <summary>Whether a loaded installed inventory has no modules and no error.</summary>
    public bool IsInstalledEmpty
    {
        get
        {
            lock (_gate)
            {
                return _hasLoadedInstalled
                    && _installedFeed.Items.Count == 0
                    && _installedFeed.Error is null
                    && !_installedFeed.IsLoading
                    && !_installedFeed.IsLoadingMore;
            }
        }
    }

    /// <summary>Last presented installed inventory load error, cleared by a new load.</summary>
    public PresentedError? InstalledError => _installedFeed.Error;

    /// <summary>Accumulated deduplicated registry offers in page order.</summary>
    public IReadOnlyList<ModuleOffer> RegistryOffers => _registryFeed.Items;

    /// <summary>Deterministic read-only projection of the loaded registry offers: Default,
    /// named-group, Optional and Available sections with per-offer flags, dependencies, platforms,
    /// installed and update state. It never installs or updates a module.</summary>
    public ModuleRegistryProjection RegistryProjection
    {
        get
        {
            lock (_gate)
            {
                var offers = _registryFeed.Items;
                return ModuleManagerProjection.ProjectRegistry(offers);
            }
        }
    }

    /// <summary>Metadata observed with the displayed registry page, or null before first page or
    /// after invalidation cleared it.</summary>
    public ModuleRegistrySummary? Registry
    {
        get { lock (_gate) return _registry; }
    }

    /// <summary>Registry source that supplied the displayed offers.</summary>
    public string? RegistrySource => Registry?.Source;

    /// <summary>Registry document name.</summary>
    public string? RegistryName => Registry?.Name;

    /// <summary>Registry document issue time.</summary>
    public DateTimeOffset? RegistryIssuedAt => Registry?.IssuedAt;

    /// <summary>Registry document expiry time.</summary>
    public DateTimeOffset? RegistryExpiresAt => Registry?.ExpiresAt;

    /// <summary>Whether the displayed registry observation was reported stale.</summary>
    public bool RegistryStale => Registry?.Stale ?? false;

    /// <summary>Registry observation warning, when present.</summary>
    public string? RegistryWarning => Registry?.Warning;

    /// <summary>Child registries reported by the signed root index, with their staleness and
    /// warnings as returned by the host.</summary>
    public IReadOnlyList<ModuleRegistrySourceInfo> RegistrySources => Registry?.Sources ?? [];

    /// <summary>Number of registry entries hidden because they do not support this platform.</summary>
    public int RegistryHiddenForPlatform => Registry?.HiddenForPlatform ?? 0;

    /// <summary>Registry page stamp, or null before load or during invalidation.</summary>
    public StateStamp? RegistryStamp => _registryFeed.Stamp;

    /// <summary>Opaque cursor for the next registry page, when one exists.</summary>
    public string? RegistryNextCursor => _registryFeed.NextCursor;

    /// <summary>Whether another registry page can be requested.</summary>
    public bool RegistryHasMore => _registryFeed.HasMore;

    /// <summary>Whether the registry first page is currently loading.</summary>
    public bool IsLoadingRegistry => _registryFeed.IsLoading;

    /// <summary>Whether an additional registry page is currently loading.</summary>
    public bool IsLoadingMoreRegistry => _registryFeed.IsLoadingMore;

    /// <summary>Whether a loaded registry page is being refreshed in place.</summary>
    public bool IsRefreshingRegistry
    {
        get
        {
            lock (_gate)
                return _hasLoadedRegistry && _registryFeed.IsLoading;
        }
    }

    /// <summary>Whether a registry page has been committed for the current stamp.</summary>
    public bool HasLoadedRegistry
    {
        get { lock (_gate) return _hasLoadedRegistry; }
    }

    /// <summary>Whether a loaded registry page has no offers and no error.</summary>
    public bool IsRegistryEmpty
    {
        get
        {
            lock (_gate)
            {
                return _hasLoadedRegistry
                    && _registryFeed.Items.Count == 0
                    && _registryFeed.Error is null
                    && !_registryFeed.IsLoading
                    && !_registryFeed.IsLoadingMore;
            }
        }
    }

    /// <summary>Last presented registry load error, cleared by a new load.</summary>
    public PresentedError? RegistryError => _registryFeed.Error;

    /// <summary>Currently selected installed module id, preserved across catalog refreshes until
    /// explicitly cleared.</summary>
    public string? SelectedModuleId
    {
        get { lock (_gate) return _selectedModuleId; }
    }

    /// <summary>Selected installed module detail and audit observation, or null while loading,
    /// after invalidation, or after a refusal.</summary>
    public ModuleDetail? SelectedModule
    {
        get { lock (_gate) return _detail; }
    }

    /// <summary>Whether a selected module detail is currently displayed.</summary>
    public bool HasSelectedModule => SelectedModule is not null;

    /// <summary>Projection of the selected module detail with the displayed inventory duplicate
    /// and audit context, or null while no detail is displayed. Never loads or mutates.</summary>
    public ModuleInstalledRow? SelectedModuleRow
    {
        get
        {
            lock (_gate)
            {
                return _detail is null
                    ? null
                    : ModuleManagerProjection.ProjectInstalledModule(
                        _detail.Module,
                        _inventory,
                        selected: true);
            }
        }
    }

    /// <summary>Trust and catalog audit observation for the selected module.</summary>
    public ModuleAuditSummary? SelectedModuleAudit => SelectedModule?.Audit;

    /// <summary>Warnings observed for the selected module.</summary>
    public IReadOnlyList<string> SelectedModuleWarnings => SelectedModule?.Warnings ?? [];

    /// <summary>Catalog generation carried by the selected module detail.</summary>
    public string? SelectedModuleGeneration => SelectedModule?.CatalogGeneration;

    /// <summary>State revision carried by the selected module detail.</summary>
    public long? SelectedModuleStateRevision => SelectedModule?.StateRevision;

    /// <summary>Stamp bound to the selected module detail: its generation, revision and daemon
    /// epoch from the typed record.</summary>
    public StateStamp? SelectedModuleStamp
    {
        get { lock (_gate) return _detailStamp; }
    }

    /// <summary>Whether a selected module detail request is in flight.</summary>
    public bool IsLoadingDetail
    {
        get { lock (_gate) return _isLoadingDetail; }
    }

    /// <summary>Last presented detail load error, cleared by a new selection.</summary>
    public PresentedError? DetailError
    {
        get { lock (_gate) return _detailError; }
    }

    /// <summary>Selects one read-only pane of the modules surface without starting a load.</summary>
    public void SelectTab(ModulesTab tab)
    {
        if (tab is not (ModulesTab.Installed or ModulesTab.Registry))
            throw new ArgumentOutOfRangeException(nameof(tab));
        bool changed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = _activeTab != tab;
            _activeTab = tab;
        }
        if (changed)
            RaiseChanged();
    }

    /// <summary>Raises <see cref="UnsandboxedRequested"/> to open a reviewed unsandboxed grant
    /// plan for one module id. Performs no host call and never mutates anything.</summary>
    public bool RequestUnsandboxedGrant(string moduleId) =>
        RequestUnsandboxed(moduleId, ModuleUnsandboxedAction.Grant);

    /// <summary>Raises <see cref="UnsandboxedRequested"/> to open a reviewed unsandboxed revoke
    /// plan for one module id. Performs no host call and never mutates anything.</summary>
    public bool RequestUnsandboxedRevoke(string moduleId) =>
        RequestUnsandboxed(moduleId, ModuleUnsandboxedAction.Revoke);

    private bool RequestUnsandboxed(string moduleId, ModuleUnsandboxedAction action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        UnsandboxedRequested?.Invoke(new ModuleUnsandboxedRequest(moduleId, action));
        return true;
    }

    /// <summary>Selects one pane and ensures its first page has loaded.</summary>
    public async Task SelectTabAsync(ModulesTab tab, CancellationToken ct = default)
    {
        SelectTab(tab);
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads or refreshes the first installed modules page. A previous load is
    /// cancelled; a typed refusal is captured in <see cref="InstalledError"/> while cancellation
    /// of the current request propagates.</summary>
    public async Task LoadInstalledAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        await _installedFeed.LoadFirstAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next installed modules page. A stale stamp reloads the first page; a
    /// stale or invalid cursor restarts pagination instead of surfacing a fatal error.</summary>
    public async Task LoadMoreInstalledAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        await _installedFeed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the first registry page, allowing a fresh host cache to answer without a
    /// source refresh. A previous load is cancelled.</summary>
    public Task LoadRegistryAsync(CancellationToken ct = default) =>
        LoadRegistryCoreAsync(refresh: false, ct);

    /// <summary>Refreshes the first registry page from the configured signed source. Subsequent
    /// pages of the same sequence keep the refresh flag so their cursors stay valid.</summary>
    public Task RefreshRegistryAsync(CancellationToken ct = default) =>
        LoadRegistryCoreAsync(refresh: true, ct);

    /// <summary>Loads the next registry page using the refresh mode of the current sequence. A
    /// stale stamp or stale cursor reloads the first page instead of exposing a fatal error.</summary>
    public async Task LoadMoreRegistryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        await _registryFeed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads one installed module's read-only detail and audit observation. Selecting a
    /// new module cancels the previous detail request and clears the previous detail; reselecting
    /// a cached valid module answers from the stamp-checked cache. A typed refusal is captured in
    /// <see cref="DetailError"/> while cancellation of the current request propagates.</summary>
    public async Task SelectModuleAsync(string moduleId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ct.ThrowIfCancellationRequested();
        long generation;
        CancellationToken token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!string.Equals(_selectedModuleId, moduleId, StringComparison.Ordinal))
            {
                _detail = null;
                _detailStamp = null;
            }
            _selectedModuleId = moduleId;
            _detailError = null;
            _detailGeneration++;
            generation = _detailGeneration;
            CancelDetailLocked();
            _detailCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            token = _detailCts.Token;
            _isLoadingDetail = true;
        }
        RaiseChanged();
        await LoadDetailResultAsync(moduleId, generation, token).ConfigureAwait(false);
    }

    /// <summary>Cancels any in-flight detail request and clears the selection and detail state.</summary>
    public void ClearSelection()
    {
        bool changed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            changed = _selectedModuleId is not null
                || _detail is not null
                || _detailStamp is not null
                || _detailError is not null
                || _isLoadingDetail;
            _selectedModuleId = null;
            _detail = null;
            _detailStamp = null;
            _detailError = null;
            _detailGeneration++;
            CancelDetailLocked();
            _isLoadingDetail = false;
        }
        if (changed)
            RaiseChanged();
    }

    /// <summary>Ensures the active pane's first page has loaded once. Returns immediately when the
    /// first page is already loaded or currently loading; a previous error is retried.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ModulesTab tab;
        bool installedLoaded;
        bool registryLoaded;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            tab = _activeTab;
            installedLoaded = _hasLoadedInstalled;
            registryLoaded = _hasLoadedRegistry;
        }
        if (tab == ModulesTab.Installed)
        {
            if (!installedLoaded && !_installedFeed.IsLoading && !_installedFeed.IsLoadingMore)
                await _installedFeed.LoadFirstAsync(ct).ConfigureAwait(false);
            return;
        }
        if (!registryLoaded && !_registryFeed.IsLoading && !_registryFeed.IsLoadingMore)
            await LoadRegistryCoreAsync(refresh: false, ct).ConfigureAwait(false);
    }

    /// <summary>Refreshes the active pane from the typed API and reloads the selected detail when
    /// one is selected. Registry refresh requests a source fetch; installed reads are fresh reads
    /// of the host inventory.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ModulesTab tab;
        string? selectedId;
        long detailGeneration;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            tab = _activeTab;
            selectedId = _selectedModuleId;
            detailGeneration = _detailGeneration;
        }
        if (tab == ModulesTab.Registry)
            await LoadRegistryCoreAsync(refresh: true, ct).ConfigureAwait(false);
        else
            await _installedFeed.LoadFirstAsync(ct).ConfigureAwait(false);
        if (selectedId is not null)
        {
            await RefreshSelectedModuleIfCurrentAsync(
                selectedId,
                detailGeneration,
                ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _detailGeneration++;
            CancelDetailLocked();
            _isLoadingDetail = false;
            _appliedInventoryTag = null;
            _appliedRegistryTag = null;
            _inventoryStamp = null;
            _registryStamp = null;
            _inventory = null;
            _registry = null;
        }
        _installedFeed.Changed -= OnInstalledChanged;
        _registryFeed.Changed -= OnRegistryChanged;
        _registryFeed.Invalidated -= OnRegistryInvalidated;
        if (_state is not null)
        {
            _state.CatalogChanged -= OnDetailCatalogChanged;
            _state.ResyncRequired -= OnDetailResyncRequired;
            _state.DomainInvalidated -= OnDetailDomainInvalidated;
            _state.StampChanged -= OnDetailStampChanged;
        }
        _installedFeed.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _registryFeed.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _cache?.Dispose();
    }

    private async Task LoadRegistryCoreAsync(bool refresh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        var previous = _registryRefreshHint.Value;
        _registryRefreshHint.Value = refresh;
        try
        {
            await _registryFeed.LoadFirstAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _registryRefreshHint.Value = previous;
        }
    }

    private async Task<PagedPage<ModuleInfo>> LoadInstalledPageAsync(
        PageRequest request,
        CancellationToken ct)
    {
        var response = await _api.QueryModulesAsync(
            new ModulesQuery(IncludeHealth: true, Page: request),
            ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var stamp = new StateStamp(
            response.Generation,
            response.StateRevision,
            response.DaemonEpoch);
        var summary = new ModuleInventorySummary(
            response.TrustMode,
            response.Root,
            response.BundledRoots,
            response.Audit,
            response.Warnings,
            response.DuplicateIds,
            response.HealthAvailable,
            response.ObservedAt);
        return new PagedPage<ModuleInfo>(
            new Page<ModuleInfo>(
                response.Items,
                response.NextCursor,
                response.Generation,
                response.StateRevision,
                response.DaemonEpoch),
            new ModuleInventoryPageTag(stamp, summary));
    }

    private async Task<PagedPage<ModuleOffer>> LoadRegistryPageAsync(
        PageRequest request,
        CancellationToken ct)
    {
        bool refresh;
        lock (_gate)
        {
            refresh = request.Cursor is not null
                ? _registrySequenceRefresh
                : _registryRefreshHint.Value ?? _registrySequenceRefresh;
        }
        var response = await _api.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(refresh, request),
            ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var stamp = new StateStamp(
            response.Generation,
            response.StateRevision,
            response.DaemonEpoch);
        var summary = new ModuleRegistrySummary(
            response.Source,
            response.Name,
            response.IssuedAt,
            response.ExpiresAt,
            response.Stale,
            response.Warning,
            response.Sources,
            response.HiddenForPlatform);
        return new PagedPage<ModuleOffer>(
            new Page<ModuleOffer>(
                response.Items,
                response.NextCursor,
                response.Generation,
                response.StateRevision,
                response.DaemonEpoch),
            new ModuleRegistryPageTag(
                stamp,
                summary,
                refresh,
                request.Cursor is null));
    }

    private async Task<ModuleDetail> LoadDetailAsync(string moduleId, CancellationToken ct)
    {
        if (_cache is null)
            return await _api.GetModuleAsync(moduleId, ct).ConfigureAwait(false);
        var descriptor = new QueryDescriptor(
            new QueryKey("module-detail", moduleId),
            ["modules"]);
        if (_cache.TryGet(descriptor.Key, out ModuleDetail cached))
            return cached;
        return await _cache.GetOrLoadAsync(
            descriptor,
            async token =>
            {
                var detail = await _api.GetModuleAsync(moduleId, token).ConfigureAwait(false);
                if (IsDetailStale(detail))
                {
                    throw new ApiException(new ApiError(
                        ApiErrorCodes.StaleCursor,
                        "The module detail belongs to a stale daemon epoch or catalog generation; retry the request.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["daemonEpoch"] = _state?.CurrentStamp?.DaemonEpoch ?? string.Empty,
                        }));
                }
                return detail;
            },
            ct).ConfigureAwait(false);
    }

    private bool IsDetailStale(ModuleDetail detail)
    {
        if (_state?.CurrentStamp is not { } current)
            return false;
        return !string.Equals(detail.DaemonEpoch, current.DaemonEpoch, StringComparison.Ordinal)
            || !string.Equals(detail.CatalogGeneration, current.CatalogGeneration, StringComparison.Ordinal);
    }

    private async Task LoadDetailResultAsync(
        string moduleId,
        long generation,
        CancellationToken token)
    {
        try
        {
            var detail = await LoadDetailAsync(moduleId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var changed = false;
            var stale = false;
            lock (_gate)
            {
                if (_disposed
                    || generation != _detailGeneration
                    || !string.Equals(_selectedModuleId, moduleId, StringComparison.Ordinal))
                {
                    return;
                }
                token.ThrowIfCancellationRequested();
                if (IsDetailStale(detail))
                {
                    ApplyDetailErrorLocked(generation, ErrorPresenter.Present(new ApiError(
                        DesktopErrorCodes.StateStale,
                        "The module detail was superseded by a daemon epoch or catalog change; retry the request.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["moduleId"] = moduleId,
                        })));
                    stale = true;
                }
                else
                {
                    _detail = detail;
                    _detailStamp = BuildDetailStamp(detail);
                    _detailError = null;
                    _isLoadingDetail = false;
                    CompleteDetailLocked();
                    changed = true;
                }
            }
            if (stale)
            {
                _cache?.Invalidate(new QueryKey("module-detail", moduleId));
                RaiseChanged();
            }
            else if (changed)
            {
                RaiseChanged();
            }
        }
        catch (OperationCanceledException)
        {
            var current = false;
            lock (_gate)
            {
                if (_disposed || generation != _detailGeneration)
                    return;
                _isLoadingDetail = false;
                CompleteDetailLocked();
                current = true;
            }
            if (current)
                RaiseChanged();
            throw;
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.StaleCursor)
        {
            _cache?.Invalidate(new QueryKey("module-detail", moduleId));
            ApplyDetailError(generation, ErrorPresenter.Present(new ApiError(
                DesktopErrorCodes.StateStale,
                "The module detail was superseded by a daemon epoch or catalog change; retry the request.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = moduleId,
                })));
        }
        catch (ApiException exception)
        {
            ApplyDetailError(generation, ErrorPresenter.Present(exception.Error));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ApplyDetailError(generation, ErrorPresenter.Present(exception));
        }
    }

    private async Task RefreshSelectedModuleIfCurrentAsync(
        string moduleId,
        long expectedGeneration,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long generation;
        CancellationToken token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!string.Equals(_selectedModuleId, moduleId, StringComparison.Ordinal)
                || _detailGeneration != expectedGeneration)
            {
                return;
            }
            _detailGeneration++;
            generation = _detailGeneration;
            _detailError = null;
            CancelDetailLocked();
            _detailCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            token = _detailCts.Token;
            _isLoadingDetail = true;
            _cache?.Invalidate(new QueryKey("module-detail", moduleId));
        }
        RaiseChanged();
        await LoadDetailResultAsync(moduleId, generation, token).ConfigureAwait(false);
    }

    private static StateStamp? BuildDetailStamp(ModuleDetail detail) =>
        detail is null
            ? null
            : new StateStamp(
                detail.CatalogGeneration,
                detail.StateRevision,
                detail.DaemonEpoch);

    private void ApplyDetailError(long generation, PresentedError error)
    {
        var changed = false;
        lock (_gate)
        {
            if (_disposed || generation != _detailGeneration)
                return;
            ApplyDetailErrorLocked(generation, error);
            changed = true;
        }
        if (changed)
            RaiseChanged();
    }

    private void ApplyDetailErrorLocked(long generation, PresentedError error)
    {
        if (_disposed || generation != _detailGeneration)
            return;
        _detailError = error;
        _isLoadingDetail = false;
        CompleteDetailLocked();
    }

    private void OnInstalledChanged()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            var stamp = _installedFeed.Stamp;
            if (stamp is null)
            {
                _hasLoadedInstalled = false;
                _inventory = null;
                _inventoryStamp = null;
                _appliedInventoryTag = null;
            }
            else
            {
                _hasLoadedInstalled = true;
                var tag = _installedFeed.CommittedTag;
                if (tag is ModuleInventoryPageTag committed
                    && committed.Stamp == stamp.Value
                    && !ReferenceEquals(tag, _appliedInventoryTag))
                {
                    _inventory = committed.Summary;
                    _inventoryStamp = stamp;
                    _appliedInventoryTag = tag;
                }
                else if (_inventoryStamp != stamp)
                {
                    _inventory = null;
                    _inventoryStamp = stamp;
                    _appliedInventoryTag = null;
                }
            }
        }
        RaiseChanged();
    }

    private void OnRegistryChanged()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            var stamp = _registryFeed.Stamp;
            if (stamp is null)
            {
                _hasLoadedRegistry = false;
                _registry = null;
                _registryStamp = null;
                _appliedRegistryTag = null;
            }
            else
            {
                _hasLoadedRegistry = true;
                var tag = _registryFeed.CommittedTag;
                if (tag is ModuleRegistryPageTag committed
                    && committed.Stamp == stamp.Value
                    && !ReferenceEquals(tag, _appliedRegistryTag))
                {
                    _registry = committed.Summary;
                    _registryStamp = stamp;
                    if (committed.FirstPage)
                        _registrySequenceRefresh = committed.Refresh;
                    _appliedRegistryTag = tag;
                }
                else if (_registryStamp != stamp)
                {
                    _registry = null;
                    _registryStamp = stamp;
                    _appliedRegistryTag = null;
                }
            }
        }
        RaiseChanged();
    }

    private void OnRegistryInvalidated()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _registrySequenceRefresh = false;
            _appliedRegistryTag = null;
        }
    }

    private void OnDetailCatalogChanged(CatalogChangedEvent _) =>
        InvalidateSelectedModule(dedupeReset: true);

    private void OnDetailResyncRequired(ResyncRequiredEvent _) =>
        InvalidateSelectedModule(dedupeReset: true);

    private void OnDetailStampChanged(StateStamp stamp)
    {
        var invalidate = false;
        lock (_gate)
        {
            if (_disposed || _selectedModuleId is null)
                return;
            invalidate = _detailStamp is { } detailStamp && !detailStamp.SameEpoch(stamp);
        }
        if (invalidate)
            InvalidateSelectedModule(dedupeReset: false);
    }

    private void OnDetailDomainInvalidated(DomainChangedEvent change)
    {
        if (string.Equals(change.Domain, "modules", StringComparison.Ordinal))
            InvalidateSelectedModule(dedupeReset: false, sameScope: true);
    }

    private void InvalidateSelectedModule(bool dedupeReset, bool sameScope = false)
    {
        string? moduleId;
        long generation;
        lock (_gate)
        {
            if (_disposed || _selectedModuleId is null)
                return;
            if (dedupeReset && _state is not null)
            {
                var resetVersion = _state.ResetVersion;
                if (_lastDetailResetVersion == resetVersion)
                    return;
                _lastDetailResetVersion = resetVersion;
            }
            moduleId = _selectedModuleId;
            if (!sameScope)
            {
                _detail = null;
                _detailStamp = null;
            }
            _detailError = null;
            _detailGeneration++;
            generation = _detailGeneration;
            CancelDetailLocked();
            _isLoadingDetail = sameScope;
        }
        RaiseChanged();
        _ = ReloadSelectedModuleAsync(moduleId, generation);
    }

    private async Task ReloadSelectedModuleAsync(string moduleId, long expectedGeneration)
    {
        try
        {
            await RefreshSelectedModuleIfCurrentAsync(
                moduleId,
                expectedGeneration,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            var error = ErrorPresenter.Present(exception);
            lock (_gate)
            {
                if (_disposed
                    || !string.Equals(_selectedModuleId, moduleId, StringComparison.Ordinal))
                {
                    return;
                }
                _detailError = error;
                _isLoadingDetail = false;
            }
            RaiseChanged();
        }
    }

    private sealed record ModuleInventoryPageTag(
        StateStamp Stamp,
        ModuleInventorySummary Summary);

    private sealed record ModuleRegistryPageTag(
        StateStamp Stamp,
        ModuleRegistrySummary Summary,
        bool Refresh,
        bool FirstPage);

    private void CompleteDetailLocked()
    {
        _detailCts?.Dispose();
        _detailCts = null;
    }

    private void CancelDetailLocked()
    {
        if (_detailCts is null)
            return;
        try
        {
            _detailCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _detailCts.Dispose();
        _detailCts = null;
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }
}
