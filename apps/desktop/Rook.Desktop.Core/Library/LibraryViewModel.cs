using System.Globalization;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Library;

/// <summary>Toolkit-neutral library/search read model over the typed overview, module inventory
/// and signed module registry queries. It combines installed overview game cards with game-kind
/// registry offers into installed and available partitions, maps ids through declared module game
/// contributions and the documented <see cref="GameIdAliases"/> rule, searches deterministic row
/// facts, marks trigger-suggested offers from an injected host source, exposes selection and an
/// install-request event seam without issuing installation itself, and carries the module-supplied
/// surface view from the overview snapshot with delegated surface edits through
/// <see cref="ISurfaceApi"/>. Catalog, resync, daemon epoch and matching domain invalidations
/// (including host <c>surfaces</c> events and external-write resyncs) reload the model while
/// preserving the selected row and search text, and a missing typed capability is presented as
/// a typed error instead of fabricated data.</summary>
public sealed class LibraryViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyList<string> LibraryDomains = ["games", "modules", "surfaces"];
    private const int MaximumPageSize = 200;
    private const int MaximumPaginationRestarts = 3;
    private const string GameKind = "game";

    /// <summary>Upper bound for the optional "Found in Discover" secondary block shown in Library
    /// when the installed search expression also matches available registry offers.</summary>
    public const int MaximumLibraryDiscoverMatches = 5;

    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly IActiveTriggerSource? _triggerSource;
    private readonly QueryCache? _cache;
    private readonly QueryDescriptor _descriptor;
    private readonly int _pageSize;
    private readonly int _maxPages;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _editGate = new(1, 1);
    private LibraryData? _data;
    private StateStamp? _stamp;
    private IReadOnlyList<ModuleSurface> _surfaces = [];
    private long _surfaceVersion;
    private DateTimeOffset? _observedAt;
    private IReadOnlyList<ApiDiagnostic> _apiDiagnostics = [];
    private IReadOnlyList<DiagnosticItem> _diagnostics = [];
    private HashSet<string> _activeTriggers = new(StringComparer.Ordinal);
    private long _triggerVersion;
    private IReadOnlyList<LibraryIndexedRow> _allEntries = [];
    private IReadOnlyList<LibraryGameRow> _allRows = [];
    private IReadOnlyList<LibraryGameRow> _installedRows = [];
    private IReadOnlyList<LibraryGameRow> _availableRows = [];
    private IReadOnlyList<LibraryGameRow> _visibleRows = [];
    private IReadOnlyList<LibraryGameRow> _visibleInstalledRows = [];
    private IReadOnlyList<LibraryGameRow> _visibleAvailableRows = [];
    private IReadOnlyList<LibraryGameRow> _visibleSuggestedRows = [];
    private IReadOnlyList<LibraryGameRow> _visibleOtherAvailableRows = [];
    private IReadOnlyList<LibraryGameRow> _libraryDiscoverMatches = [];
    private string _searchText = string.Empty;
    private string _librarySearchText = string.Empty;
    private string _discoverSearchText = string.Empty;
    private string? _selectedKey;
    private PresentedError? _error;
    private PresentedError? _registryError;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _recoveryPending;
    private long _generation;
    private long _lastResetVersion;
    private CancellationTokenSource? _loadCts;
    private TaskCompletionSource? _loadCompletion;
    private Task _activeLoad = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Creates the library read model over the typed application API. Supplying a state
    /// coordinator binds reads to its stamp and triggers invalidation/reload on catalog, resync,
    /// epoch and matching domain events. Supplying an active-trigger source enables advisory
    /// trigger suggestions; Core never probes the platform itself.</summary>
    /// <param name="api">Typed application API supplying overview, module inventory and signed
    /// module registry reads.</param>
    /// <param name="state">Optional shared state coordinator.</param>
    /// <param name="activeTriggerSource">Optional host-owned active trigger source.</param>
    /// <param name="pageSize">Bounded page size for module inventory and registry pagination,
    /// 1 through 200.</param>
    /// <param name="maxPages">Maximum pages followed for each paginated read before the response
    /// is refused as a malformed cursor.</param>
    public LibraryViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null,
        IActiveTriggerSource? activeTriggerSource = null,
        int pageSize = 50,
        int maxPages = 64)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (pageSize is < 1 or > MaximumPageSize)
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                $"Page size must be between 1 and {MaximumPageSize}.");
        if (maxPages < 1)
            throw new ArgumentOutOfRangeException(nameof(maxPages));
        _api = api;
        _state = state;
        _triggerSource = activeTriggerSource;
        _pageSize = pageSize;
        _maxPages = maxPages;
        _descriptor = new QueryDescriptor(
            new QueryKey("library", "games"),
            LibraryDomains);
        _lastResetVersion = state?.ResetVersion ?? -1;
        if (state is not null)
        {
            _cache = new QueryCache(state);
            state.DomainInvalidated += OnDomainInvalidated;
            state.CatalogChanged += OnCatalogChanged;
            state.ResyncRequired += OnResyncRequired;
            state.StampChanged += OnStampChanged;
            state.StatusChanged += OnStateStatusChanged;
        }
    }

    /// <summary>Raised after any observable library surface state changes.</summary>
    public event Action? Changed;

    /// <summary>Raised when a surface asks to install one available signed registry game offer.
    /// This is a shell wiring seam only: the library model performs no mutation, carries no
    /// consent and a trigger suggestion never authorizes the request.</summary>
    public event Action<LibraryInstallRequest>? InstallRequested;

    /// <summary>Whether a library snapshot has been committed for the current state.</summary>
    public bool HasLoaded
    {
        get { lock (_gate) return _hasLoaded; }
    }

    /// <summary>Whether a library load is currently in flight.</summary>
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

    /// <summary>Whether a loaded library has no installed cards and no game-kind offers, with no
    /// load error and no retained registry refusal.</summary>
    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _hasLoaded
                    && _allRows.Count == 0
                    && _error is null
                    && _registryError is null
                    && !_isLoading;
            }
        }
    }

    /// <summary>Whether loaded rows exist but the current search expression matches none.</summary>
    public bool HasNoMatches
    {
        get
        {
            lock (_gate)
                return _hasLoaded && _allRows.Count > 0 && _visibleRows.Count == 0;
        }
    }

    /// <summary>Whether a loaded snapshot has no installed rows (cards or installed offers), no
    /// load error and no in-flight load. This is the Library route empty state even when available
    /// registry offers exist.</summary>
    public bool IsInstalledEmpty
    {
        get
        {
            lock (_gate)
            {
                return _hasLoaded
                    && _installedRows.Count == 0
                    && _error is null
                    && !_isLoading;
            }
        }
    }

    /// <summary>Whether loaded installed rows exist but the Library search expression matches
    /// none of them.</summary>
    public bool HasNoInstalledMatches
    {
        get
        {
            lock (_gate)
            {
                return _hasLoaded
                    && _installedRows.Count > 0
                    && _visibleInstalledRows.Count == 0;
            }
        }
    }

    /// <summary>Whether a loaded snapshot has no available signed registry game offers, no load
    /// error, no retained registry refusal and no in-flight load. This is the Discover no-offers
    /// state.</summary>
    public bool IsAvailableEmpty
    {
        get
        {
            lock (_gate)
            {
                return _hasLoaded
                    && _availableRows.Count == 0
                    && _error is null
                    && _registryError is null
                    && !_isLoading;
            }
        }
    }

    /// <summary>Whether loaded available offers exist but the Discover search expression matches
    /// none of them.</summary>
    public bool HasNoAvailableMatches
    {
        get
        {
            lock (_gate)
            {
                return _hasLoaded
                    && _availableRows.Count > 0
                    && _visibleAvailableRows.Count == 0;
            }
        }
    }

    /// <summary>Last presented load or refresh refusal, cleared by a new load.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Presented signed-registry refusal retained for Discover when the registry could
    /// not be loaded or verified while overview games and module inventory stayed usable. The
    /// snapshot commits with no registry offers and no registry metadata, and <see cref="Error"/>
    /// remains null. Cleared by a successful registry read or a new load.</summary>
    public PresentedError? RegistryError
    {
        get { lock (_gate) return _registryError; }
    }

    /// <summary>State stamp shared by the committed overview, module and registry reads, or null
    /// before load or during invalidation.</summary>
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

    /// <summary>Time the committed overview snapshot was observed by the host.</summary>
    public DateTimeOffset? ObservedAt
    {
        get { lock (_gate) return _observedAt; }
    }

    /// <summary>Typed diagnostics returned with the committed overview snapshot.</summary>
    public IReadOnlyList<ApiDiagnostic> ApiDiagnostics
    {
        get { lock (_gate) return _apiDiagnostics; }
    }

    /// <summary>Diagnostics mapped to redacted presentation items.</summary>
    public IReadOnlyList<DiagnosticItem> Diagnostics
    {
        get { lock (_gate) return _diagnostics; }
    }

    /// <summary>Whether the committed snapshot carries any diagnostic item.</summary>
    public bool HasDiagnostics
    {
        get { lock (_gate) return _diagnostics.Count > 0; }
    }

    /// <summary>Every projected row in deterministic order: installed rows (overview card order
    /// followed by installed offer-only rows in registry order), then available offer rows in
    /// registry order. Search text does not filter this list.</summary>
    public IReadOnlyList<LibraryGameRow> AllRows
    {
        get { lock (_gate) return _allRows; }
    }

    /// <summary>Visible rows matching the current search expression, installed rows first in
    /// the same deterministic order as <see cref="AllRows"/>.</summary>
    public IReadOnlyList<LibraryGameRow> Rows
    {
        get { lock (_gate) return _visibleRows; }
    }

    /// <summary>Installed rows matching the current search expression.</summary>
    public IReadOnlyList<LibraryGameRow> InstalledGames
    {
        get { lock (_gate) return _visibleInstalledRows; }
    }

    /// <summary>Available/not-installed registry game offers matching the current search
    /// expression.</summary>
    public IReadOnlyList<LibraryGameRow> AvailableGames
    {
        get { lock (_gate) return _visibleAvailableRows; }
    }

    /// <summary>Visible available offers marked by at least one active host trigger.</summary>
    public IReadOnlyList<LibraryGameRow> SuggestedGames
    {
        get { lock (_gate) return _visibleSuggestedRows; }
    }

    /// <summary>Visible available offers not marked by any active host trigger.</summary>
    public IReadOnlyList<LibraryGameRow> OtherAvailableGames
    {
        get { lock (_gate) return _visibleOtherAvailableRows; }
    }

    /// <summary>Bounded available offers matching the non-empty Library search expression so the
    /// installed-only Library surface can show a secondary "Found in Discover" block without ever
    /// dumping the registry catalog into Library when the search is empty.</summary>
    public IReadOnlyList<LibraryGameRow> LibraryDiscoverMatches
    {
        get { lock (_gate) return _libraryDiscoverMatches; }
    }

    /// <summary>Search expression applied to visible rows. Empty or whitespace shows every row.
    /// Whitespace-separated terms must each match a row's identifiers, display name, summary,
    /// tags or contribution facts using case-insensitive ordinal substring matching. This legacy
    /// combined query applies to both partitions in addition to the scoped
    /// <see cref="LibrarySearchText"/> and <see cref="DiscoverSearchText"/> queries.</summary>
    public string SearchText
    {
        get { lock (_gate) return _searchText; }
        set
        {
            var normalized = value ?? string.Empty;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (string.Equals(_searchText, normalized, StringComparison.Ordinal))
                    return;
                _searchText = normalized;
                ApplySearchLocked();
            }
            RaiseChanged();
        }
    }

    /// <summary>Search expression owned by the installed-only Library surface. Terms filter the
    /// installed partition and the bounded <see cref="LibraryDiscoverMatches"/> block; they never
    /// filter <see cref="AvailableGames"/>.</summary>
    public string LibrarySearchText
    {
        get { lock (_gate) return _librarySearchText; }
        set
        {
            var normalized = value ?? string.Empty;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (string.Equals(_librarySearchText, normalized, StringComparison.Ordinal))
                    return;
                _librarySearchText = normalized;
                ApplySearchLocked();
            }
            RaiseChanged();
        }
    }

    /// <summary>Search expression owned by the Discover surface. Terms filter the available
    /// signed registry offer partition and never filter installed rows.</summary>
    public string DiscoverSearchText
    {
        get { lock (_gate) return _discoverSearchText; }
        set
        {
            var normalized = value ?? string.Empty;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (string.Equals(_discoverSearchText, normalized, StringComparison.Ordinal))
                    return;
                _discoverSearchText = normalized;
                ApplySearchLocked();
            }
            RaiseChanged();
        }
    }

    /// <summary>Active trigger ids from the last successful host snapshot, sorted ordinally.
    /// Unknown triggers are retained as snapshot data but only exact offer trigger intersections
    /// produce a suggestion.</summary>
    public IReadOnlyList<string> ActiveTriggers
    {
        get
        {
            lock (_gate)
            {
                var triggers = _activeTriggers.ToArray();
                Array.Sort(triggers, StringComparer.Ordinal);
                return triggers;
            }
        }
    }

    /// <summary>Authoritative module-supplied surfaces from the last committed overview snapshot
    /// or successful surface edit, in host-supplied order. Absent or empty host data is an empty
    /// list; the previous committed list is retained during same-identity refresh and
    /// invalidation until the next authoritative commit or explicit edit, and cleared on daemon
    /// epoch changes or disconnects. The shelf layer owns applying a catalog surface to visible
    /// Library/Play rows; the core row partitions and registry availability remain unchanged by
    /// this list.</summary>
    public IReadOnlyList<ModuleSurface> Surfaces
    {
        get { lock (_gate) return _surfaces; }
    }

    /// <summary>Complete module inventory from the same snapshot as the library cards.</summary>
    public IReadOnlyList<ModuleInfo> Inventory
    {
        get { lock (_gate) return _data?.Modules ?? []; }
    }

    /// <summary>Registry source that supplied the committed offers, or null before load or when
    /// the registry was unavailable.</summary>
    public string? RegistrySource
    {
        get { lock (_gate) return _data?.Registry?.Source; }
    }

    /// <summary>Registry document name observed with the committed offers, or null when none was
    /// observed.</summary>
    public string? RegistryName
    {
        get { lock (_gate) return _data?.Registry?.Name; }
    }

    /// <summary>Whether the committed registry observation was reported stale.</summary>
    public bool RegistryStale
    {
        get { lock (_gate) return _data?.Registry?.Stale ?? false; }
    }

    /// <summary>Committed registry observation warning, when present.</summary>
    public string? RegistryWarning
    {
        get { lock (_gate) return _data?.Registry?.Warning; }
    }

    /// <summary>Child registries reported by the signed root index.</summary>
    public IReadOnlyList<ModuleRegistrySourceInfo> RegistrySources
    {
        get { lock (_gate) return _data?.Registry?.Sources ?? []; }
    }

    /// <summary>Store integrations from the signed snapshot, never projected as games.</summary>
    public IReadOnlyList<ModuleOffer> Stores
    {
        get { lock (_gate) return _data?.Registry?.Stores ?? []; }
    }

    /// <summary>Verified offers and their relationships for the committed library snapshot.</summary>
    public ModuleCatalog? Catalog
    {
        get { lock (_gate) return _data?.Catalog; }
    }

    /// <summary>Exact game support and optional integrations, never install authority.</summary>
    public IReadOnlyList<ModuleOffer> IntegrationsFor(GameCard? game)
    {
        return game is null ? [] : Catalog?.ForGame(game) ?? [];
    }

    /// <summary>Number of registry entries hidden by the host because they do not support this
    /// platform.</summary>
    public int RegistryHiddenForPlatform
    {
        get { lock (_gate) return _data?.Registry?.HiddenForPlatform ?? 0; }
    }

    /// <summary>Selected row key, preserved across refreshes while the row still exists. Keys are
    /// <c>game:&lt;gameId&gt;</c> for card rows and <c>offer:&lt;offerId&gt;</c> for offer
    /// rows.</summary>
    public string? SelectedRowKey
    {
        get { lock (_gate) return _selectedKey; }
    }

    /// <summary>The selected row resolved from the committed snapshot, or null when nothing is
    /// selected or the pending key does not exist yet.</summary>
    public LibraryGameRow? SelectedRow
    {
        get
        {
            lock (_gate)
            {
                return _selectedKey is null ? null : FindRowByKeyLocked(_selectedKey);
            }
        }
    }

    /// <summary>Selected installed overview game card, when the selected row has one.</summary>
    public GameCard? SelectedGame => SelectedRow?.Game;

    /// <summary>Selected signed registry offer, when the selected row has one.</summary>
    public ModuleOffer? SelectedOffer => SelectedRow?.Offer;

    /// <summary>Navigation-ready game id for the selected row. A pending <c>SelectGame</c>
    /// selection reports the requested id before load; available offers without a known game id
    /// report null.</summary>
    public string? SelectedGameId
    {
        get
        {
            lock (_gate)
            {
                var row = _selectedKey is null ? null : FindRowByKeyLocked(_selectedKey);
                if (row?.GameId is { } gameId)
                    return gameId;
                if (row?.Game is { } game)
                    return game.GameId;
                if (_selectedKey is not null
                    && _selectedKey.StartsWith(
                        LibraryProjection.GameKeyPrefix,
                        StringComparison.Ordinal))
                {
                    return _selectedKey[LibraryProjection.GameKeyPrefix.Length..];
                }
                return null;
            }
        }
    }

    /// <summary>Selected registry offer id, when the selected row has one or a pending
    /// <c>SelectOffer</c> selection names one.</summary>
    public string? SelectedOfferId
    {
        get
        {
            lock (_gate)
            {
                var row = _selectedKey is null ? null : FindRowByKeyLocked(_selectedKey);
                if (row?.OfferId is { } offerId)
                    return offerId;
                if (_selectedKey is not null
                    && _selectedKey.StartsWith(
                        LibraryProjection.OfferKeyPrefix,
                        StringComparison.Ordinal))
                {
                    return _selectedKey[LibraryProjection.OfferKeyPrefix.Length..];
                }
                return null;
            }
        }
    }

    /// <summary>Module id associated with the selected row, when one is known.</summary>
    public string? SelectedModuleId
    {
        get
        {
            lock (_gate)
            {
                var row = _selectedKey is null ? null : FindRowByKeyLocked(_selectedKey);
                if (row is not null)
                    return row.ModuleId ?? row.OfferId;
                if (_selectedKey is not null
                    && _selectedKey.StartsWith(
                        LibraryProjection.OfferKeyPrefix,
                        StringComparison.Ordinal))
                {
                    return _selectedKey[LibraryProjection.OfferKeyPrefix.Length..];
                }
                return null;
            }
        }
    }

    /// <summary>Loads the library once. Returns immediately when a snapshot is already loaded;
    /// concurrent callers join the active load. A previous error is retried.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad? pending = null;
        Task loadTask;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hasLoaded && !_isLoading)
                return;
            if (_loadCompletion is { Task.IsCompleted: false })
            {
                loadTask = _activeLoad;
            }
            else
            {
                pending = PrepareLoadLocked(
                    force: false,
                    refreshRegistry: false,
                    ct);
                loadTask = pending.Value.Completion.Task;
            }
        }
        if (pending is { } started)
            Launch(started);
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forces a fresh read of the overview, installed module inventory (when game offers
    /// exist) and signed module registry from the configured source, replacing any in-flight
    /// load. A failed refresh keeps the last committed data and exposes the new error.</summary>
    public Task RefreshAsync(CancellationToken ct = default) => ReloadAsync(refreshRegistry: true, ct);

    /// <summary>Refresh games and their module views after an edit without forcing an
    /// online update of the add-on catalog.</summary>
    public Task RefreshGamesAsync(CancellationToken ct = default) => ReloadAsync(refreshRegistry: false, ct);

    private async Task ReloadAsync(bool refreshRegistry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            pending = PrepareLoadLocked(force: true, refreshRegistry, ct) with
            {
                // Only explicit game edits may reuse a catalog. State invalidation,
                // resync and a manual refresh always perform authoritative reads.
                Previous = !refreshRegistry && _data?.Registry is { Stale: false } ? _data : null,
            };
        }
        Launch(pending);
        await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Re-reads the injected host active-trigger snapshot and recomputes trigger
    /// suggestions without issuing API reads. A failing trigger source keeps the previous
    /// snapshot and rows rather than failing the library.</summary>
    public void RefreshTriggers()
    {
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        if (!TryReadActiveTriggers(out var triggers))
            return;
        var changed = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (!_activeTriggers.SetEquals(triggers))
            {
                _activeTriggers = triggers;
                _triggerVersion++;
                changed = true;
            }
            if (changed && _hasLoaded)
                RebuildRowsLocked();
        }
        if (changed)
            RaiseChanged();
    }

    /// <summary>Selects one row by its exact key or by a <c>game:</c>/<c>offer:</c> alias key.
    /// Unknown keys are kept pending so a restored selection can resolve after the next load, and
    /// are cleared when a committed snapshot does not contain them.</summary>
    public void SelectRow(string? rowKey)
    {
        if (rowKey is not null && string.IsNullOrWhiteSpace(rowKey))
            throw new ArgumentException("A selected row key must not be empty.", nameof(rowKey));
        SetSelectionKey(rowKey);
    }

    /// <summary>Selects an installed game by id, matching through the documented short/qualified
    /// <c>eco:</c> alias rule. Pass null to clear the selection.</summary>
    public void SelectGame(string? gameId)
    {
        if (gameId is not null && string.IsNullOrWhiteSpace(gameId))
            throw new ArgumentException("A selected game id must not be empty.", nameof(gameId));
        SetSelectionKey(gameId is null ? null : LibraryProjection.GameKeyPrefix + gameId);
    }

    /// <summary>Selects a registry offer by id. Pass null to clear the selection.</summary>
    public void SelectOffer(string? offerId)
    {
        if (offerId is not null && string.IsNullOrWhiteSpace(offerId))
            throw new ArgumentException("A selected offer id must not be empty.", nameof(offerId));
        SetSelectionKey(offerId is null ? null : LibraryProjection.OfferKeyPrefix + offerId);
    }

    /// <summary>Clears the selected row.</summary>
    public void ClearSelection() => SetSelectionKey(null);

    /// <summary>Raises <see cref="InstallRequested"/> for one available game offer row. Returns
    /// false when the key does not resolve to an available offer (missing, installed, or not a
    /// game offer). This performs no API call and never installs anything.</summary>
    public bool RequestInstall(string rowKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rowKey);
        LibraryGameRow? row;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            row = FindRowByKeyLocked(rowKey);
        }
        if (row is null
            || row.Section != LibraryGameSection.Available
            || row.Offer is not { } offer)
        {
            return false;
        }
        var request = new LibraryInstallRequest(
            row.Key,
            offer.Id,
            row.GameId,
            offer,
            row.Suggested);
        InstallRequested?.Invoke(request);
        return true;
    }

    /// <summary>Raises <see cref="InstallRequested"/> for the currently selected available game
    /// offer. Returns false when nothing installable is selected.</summary>
    public bool RequestInstallSelected()
    {
        string? key;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            key = _selectedKey;
        }
        return key is not null && RequestInstall(key);
    }

    /// <summary>Delegates one surface edit to the typed application API and commits the returned
    /// authoritative surface into the exposed snapshot, preserving the position of an existing
    /// surface with the same id. Typed API failures and cancellation propagate without changing
    /// the current snapshot; a missing surface capability is refused with
    /// <see cref="ApiErrorCodes.CapabilityUnavailable"/> rather than writing an alternate store.
    /// </summary>
    public async Task<ModuleSurface> EditSurfaceAsync(
        SurfaceEdit edit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        if (_api is not ISurfaceApi surfaceApi)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Surface editing is not provided by this application API.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "surfaces",
                }));
        }
        ct.ThrowIfCancellationRequested();
        await _editGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
            var updated = await surfaceApi.EditSurfaceAsync(edit, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var changed = false;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var next = ReplaceSurface(_surfaces, updated);
                if (next is not null)
                {
                    _surfaceVersion++;
                    _surfaces = next;
                    if (_data is not null)
                        _data = _data with { Surfaces = next };
                    changed = true;
                }
            }
            if (changed)
            {
                OnPropertyChanged(nameof(Surfaces));
                Changed?.Invoke();
            }
            return updated;
        }
        finally
        {
            _editGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _generation++;
            cts = _loadCts;
            _loadCompletion?.TrySetCanceled(CancellationToken.None);
            _loadCts = null;
            _loadCompletion = null;
            _activeLoad = Task.CompletedTask;
            _isLoading = false;
            _hasLoaded = false;
            _recoveryPending = false;
            _data = null;
            _stamp = null;
            _surfaces = [];
            _surfaceVersion++;
            _observedAt = null;
            _apiDiagnostics = [];
            _diagnostics = [];
            _error = null;
            _registryError = null;
            _allEntries = [];
            _allRows = [];
            _installedRows = [];
            _availableRows = [];
            _visibleRows = [];
            _visibleInstalledRows = [];
            _visibleAvailableRows = [];
            _visibleSuggestedRows = [];
            _visibleOtherAvailableRows = [];
            _libraryDiscoverMatches = [];
            _searchText = string.Empty;
            _librarySearchText = string.Empty;
            _discoverSearchText = string.Empty;
            _activeTriggers.Clear();
            _selectedKey = null;
        }
        CancelCts(cts);
        if (_state is not null)
        {
            _state.DomainInvalidated -= OnDomainInvalidated;
            _state.CatalogChanged -= OnCatalogChanged;
            _state.ResyncRequired -= OnResyncRequired;
            _state.StampChanged -= OnStampChanged;
            _state.StatusChanged -= OnStateStatusChanged;
        }
        _cache?.Dispose();
    }

    private PendingLoad PrepareLoadLocked(
        bool force,
        bool refreshRegistry,
        CancellationToken ct)
    {
        // Advance before canceling: cancellation continuations may run inline and observe
        // CompleteLoad, which must see the superseded generation as stale.
        _generation++;
        CancelCts(_loadCts);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loadCts = cts;
        _loadCompletion = completion;
        _activeLoad = completion.Task;
        _isLoading = true;
        _error = null;
        _registryError = null;
        _recoveryPending = false;
        if (force)
            _cache?.Invalidate(_descriptor.Key);
        return new PendingLoad(
            _generation,
            cts,
            completion,
            refreshRegistry,
            _state?.ResetVersion ?? 0,
            _state?.CurrentStamp,
            _triggerVersion,
            _surfaceVersion);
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
        var resetVersion = pending.ResetVersion;
        var startStamp = pending.StartStamp;
        var triggerVersion = pending.TriggerVersion;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var result = await LoadBundleAsync(pending, token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var outcome = CommitResult(
                    pending.Generation,
                    resetVersion,
                    startStamp,
                    triggerVersion,
                    pending.SurfaceVersion,
                    result);
                if (outcome != CommitOutcome.StaleReset)
                    break;
                if (attempt >= 2)
                {
                    throw new ApiException(new ApiError(
                        DesktopErrorCodes.StateStale,
                        "Library state changed while loading; retry the request."));
                }
                var context = CaptureLoadContext();
                resetVersion = context.ResetVersion;
                startStamp = context.Stamp;
                triggerVersion = context.TriggerVersion;
                _cache?.Invalidate(_descriptor.Key);
                token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var completion = CompleteLoad(pending, failure, canceled);
        pending.Cts.Dispose();
        if (completion == LoadCompletion.Disposed
            || (canceled && completion == LoadCompletion.Current))
        {
            pending.Completion.TrySetCanceled(CancellationToken.None);
        }
        else
        {
            pending.Completion.TrySetResult();
        }
    }

    private LoadCompletion CompleteLoad(PendingLoad pending, Exception? failure, bool canceled)
    {
        var outcome = LoadCompletion.Superseded;
        lock (_gate)
        {
            if (_disposed)
            {
                outcome = LoadCompletion.Disposed;
            }
            else if (pending.Generation == _generation
                && ReferenceEquals(_loadCompletion, pending.Completion))
            {
                outcome = LoadCompletion.Current;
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
        if (outcome == LoadCompletion.Current && (failure is not null || canceled))
            RaiseChanged();
        return outcome;
    }

    private (long ResetVersion, StateStamp? Stamp, long TriggerVersion) CaptureLoadContext()
    {
        lock (_gate)
            return (_state?.ResetVersion ?? 0, _state?.CurrentStamp, _triggerVersion);
    }

    private async Task<LibraryLoadResult> LoadBundleAsync(
        PendingLoad pending,
        CancellationToken token)
    {
        if (_cache is not null)
        {
            return await _cache.GetOrLoadAsync(
                _descriptor,
                cacheToken => LoadRawAsync(pending, cacheToken),
                token).ConfigureAwait(false);
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await LoadRawAsync(pending, token).ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.StaleCursor
                && attempt < 2)
            {
            }
        }
    }

    private async Task<LibraryLoadResult> LoadRawAsync(
        PendingLoad pending,
        CancellationToken token)
    {
        IReadOnlySet<string>? activeTriggers = null;
        if (TryReadActiveTriggers(out var triggerSnapshot))
            activeTriggers = triggerSnapshot;
        var overview = await _api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: true)
            {
                IncludeSurfaces = true,
            },
            token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var overviewStamp = new StateStamp(
            overview.CatalogGeneration,
            overview.StateRevision,
            overview.DaemonEpoch);
        IReadOnlyList<ModuleSurface> surfaces = overview.Surfaces.ToArray();
        if (pending.Previous is { } previous && previous.Stamp == overviewStamp)
        {
            ValidateStamps(overviewStamp, null, null);
            return new(previous with
            {
                Games = overview.Games,
                Diagnostics = overview.Diagnostics,
                ObservedAt = overview.ObservedAt,
                Surfaces = surfaces,
            }, activeTriggers, null);
        }
        var registryRead = LoadRegistryAsync(pending.RefreshRegistry, token);
        var inventoryRead = overview.Games.Count > 0 ? LoadModulesAsync(token) : null;
        // The overview already owns playable cards and every placement. Publish them
        // together on cold open; never replace a complete snapshot with a partial refresh.
        if ((!registryRead.IsCompleted || inventoryRead is { IsCompleted: false })
            && !HasLoaded && !pending.Cts.IsCancellationRequested)
        {
            var local = new LibraryData(overview.Games, [], [], overview.Diagnostics,
                overview.ObservedAt, overviewStamp, null, surfaces, null);
            CommitResult(pending.Generation, pending.ResetVersion, pending.StartStamp,
                pending.TriggerVersion, pending.SurfaceVersion, new(local, activeTriggers, null), localOnly: true);
        }
        if (inventoryRead is not null)
            await Task.WhenAll(registryRead, inventoryRead).ConfigureAwait(false);
        var registry = await registryRead.ConfigureAwait(false);
        if (inventoryRead is null && registry.Offers.Count > 0)
            inventoryRead = LoadModulesAsync(token);
        var modules = inventoryRead is null ? null : await inventoryRead.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        ValidateStamps(overviewStamp, registry.Stamp, modules?.Stamp);
        IReadOnlyList<ModuleInfo> installedModules = modules?.Modules ?? [];
        var data = new LibraryData(
            overview.Games,
            installedModules,
            registry.Offers,
            overview.Diagnostics,
            overview.ObservedAt,
            overviewStamp,
            registry.Metadata,
            surfaces,
            registry.Metadata is { } metadata
                ? new ModuleCatalog(registry.Offers.Concat(metadata.Stores).Concat(metadata.Providers), installedModules)
                : null);
        return new LibraryLoadResult(data, activeTriggers, registry.RegistryError);
    }

    private async Task<RegistryLoad> LoadRegistryAsync(
        bool refresh,
        CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            var offers = new List<ModuleOffer>();
            var stores = new List<ModuleOffer>();
            var providers = new List<ModuleOffer>();
            var seenOffers = new HashSet<string>(StringComparer.Ordinal);
            var seenCursors = new HashSet<string>(StringComparer.Ordinal);
            StateStamp? stamp = null;
            LibraryRegistryMetadata? metadata = null;
            string? cursor = null;
            for (var pages = 1; ; pages++)
            {
                if (pages > _maxPages)
                    throw MalformedCursor("module-registry", "page-limit", pages - 1);
                ModuleRegistryPage response;
                try
                {
                    response = await _api.QueryModuleRegistryAsync(
                        new ModuleRegistryQuery(
                            refresh,
                            new PageRequest(_pageSize, cursor)),
                        token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                }
                catch (ApiException exception) when (IsRestartableCursor(exception, cursor))
                {
                    if (attempt + 1 >= MaximumPaginationRestarts)
                        throw;
                    break;
                }
                catch (ApiException exception) when (
                    exception.Error.Code == ModuleErrorCodes.RegistryUnavailable)
                {
                    return new RegistryLoad(
                        [],
                        stamp,
                        null,
                        ErrorPresenter.Present(exception));
                }

                var responseStamp = new StateStamp(
                    response.Generation,
                    response.StateRevision,
                    response.DaemonEpoch);
                if (stamp is { } expected)
                {
                    if (expected != responseStamp)
                    {
                        if (attempt + 1 >= MaximumPaginationRestarts)
                        {
                            throw StaleStamp(
                                "The module registry page stamp changed while paging; retry the request.");
                        }
                        break;
                    }
                }
                else
                {
                    stamp = responseStamp;
                    metadata = new LibraryRegistryMetadata(
                        response.Source,
                        response.Name,
                        response.IssuedAt,
                        response.ExpiresAt,
                        response.Stale,
                        response.Warning,
                        response.Sources,
                        response.HiddenForPlatform, stores, providers);
                }

                foreach (var offer in response.Items)
                {
                    if (!seenOffers.Add(offer.Id))
                        continue;
                    if (IsGameOffer(offer))
                        offers.Add(offer);
                    else if (offer is { Kind: "extension", Group: "stores" })
                        stores.Add(offer);
                    else if (offer is { Kind: "extension" })
                        providers.Add(offer);
                }

                if (response.NextCursor is null)
                    return new RegistryLoad(offers, responseStamp, metadata!, null);
                if (string.IsNullOrWhiteSpace(response.NextCursor))
                    throw MalformedCursor("module-registry", "blank-next-cursor", pages);
                if (!seenCursors.Add(response.NextCursor))
                    throw MalformedCursor("module-registry", "repeated-next-cursor", pages);
                cursor = response.NextCursor;
            }
        }
    }

    private async Task<ModulesLoad> LoadModulesAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            var modules = new List<ModuleInfo>();
            var seenModules = new HashSet<string>(StringComparer.Ordinal);
            var seenCursors = new HashSet<string>(StringComparer.Ordinal);
            StateStamp? stamp = null;
            string? cursor = null;
            for (var pages = 1; ; pages++)
            {
                if (pages > _maxPages)
                    throw MalformedCursor("modules", "page-limit", pages - 1);
                ModulesPage response;
                try
                {
                    response = await _api.QueryModulesAsync(
                        new ModulesQuery(
                            IncludeHealth: false,
                            Page: new PageRequest(_pageSize, cursor)),
                        token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                }
                catch (ApiException exception) when (IsRestartableCursor(exception, cursor))
                {
                    if (attempt + 1 >= MaximumPaginationRestarts)
                        throw;
                    break;
                }

                var responseStamp = new StateStamp(
                    response.Generation,
                    response.StateRevision,
                    response.DaemonEpoch);
                if (stamp is { } expected)
                {
                    if (expected != responseStamp)
                    {
                        if (attempt + 1 >= MaximumPaginationRestarts)
                        {
                            throw StaleStamp(
                                "The installed module page stamp changed while paging; retry the request.");
                        }
                        break;
                    }
                }
                else
                {
                    stamp = responseStamp;
                }

                foreach (var module in response.Items)
                {
                    if (seenModules.Add(module.Id))
                        modules.Add(module);
                }

                if (response.NextCursor is null)
                    return new ModulesLoad(modules, responseStamp);
                if (string.IsNullOrWhiteSpace(response.NextCursor))
                    throw MalformedCursor("modules", "blank-next-cursor", pages);
                if (!seenCursors.Add(response.NextCursor))
                    throw MalformedCursor("modules", "repeated-next-cursor", pages);
                cursor = response.NextCursor;
            }
        }
    }

    private void ValidateStamps(
        StateStamp overview,
        StateStamp? registry,
        StateStamp? modules)
    {
        if ((registry is { } registryStamp && registryStamp != overview)
            || (modules is { } moduleStamp && moduleStamp != overview))
        {
            throw StaleStamp(
                "The library queries returned mixed state stamps; retry the request.");
        }
        if (_state?.CurrentStamp is { } current
            && (!overview.SameEpoch(current) || overview.Revision < current.Revision))
        {
            throw StaleStamp(
                "The library queries belong to a stale catalog generation, state revision or daemon epoch; retry the request.");
        }
    }

    private CommitOutcome CommitResult(
        long generation,
        long resetVersion,
        StateStamp? startStamp,
        long triggerVersion,
        long surfaceVersion,
        LibraryLoadResult result,
        bool localOnly = false)
    {
        var surfacesChanged = false;
        lock (_gate)
        {
            if (_disposed || generation != _generation)
                return CommitOutcome.Superseded;
            if (localOnly && (_hasLoaded || _loadCompletion is null
                || _state?.CurrentStamp is { } current && (!result.Data.Stamp.SameEpoch(current)
                    || result.Data.Stamp.Revision < current.Revision)))
                return CommitOutcome.Superseded;
            if (_state is not null
                && (resetVersion != _state.ResetVersion
                    || startStamp != _state.CurrentStamp))
            {
                return CommitOutcome.StaleReset;
            }
            var data = result.Data;
            if (result.ActiveTriggers is not null && triggerVersion == _triggerVersion)
            {
                var nextTriggers = new HashSet<string>(
                    result.ActiveTriggers,
                    StringComparer.Ordinal);
                if (!_activeTriggers.SetEquals(nextTriggers))
                    _activeTriggers = nextTriggers;
            }
            if (surfaceVersion == _surfaceVersion)
            {
                var next = SurfaceSnapshots.Reuse(_surfaces, data.Surfaces);
                surfacesChanged = !ReferenceEquals(next, _surfaces);
                _surfaces = next;
                if (!ReferenceEquals(next, data.Surfaces)) data = data with { Surfaces = next };
            }
            else
            {
                data = data with { Surfaces = _surfaces };
            }
            _data = data;
            _stamp = data.Stamp;
            _observedAt = data.ObservedAt;
            _apiDiagnostics = data.Diagnostics;
            _diagnostics = data.Diagnostics
                .Select(ErrorPresenter.PresentDiagnostic)
                .ToArray();
            _hasLoaded = true;
            _isLoading = localOnly;
            _error = null;
            _registryError = result.RegistryError;
            _lastResetVersion = _state?.ResetVersion ?? _lastResetVersion;
            RebuildRowsLocked();
        }
        if (surfacesChanged)
            OnPropertyChanged(nameof(Surfaces));
        RaiseChanged();
        return CommitOutcome.Committed;
    }

    private void RebuildRowsLocked()
    {
        if (_data is null)
        {
            _allEntries = Array.Empty<LibraryIndexedRow>();
            _allRows = Array.Empty<LibraryGameRow>();
            _installedRows = Array.Empty<LibraryGameRow>();
            _availableRows = Array.Empty<LibraryGameRow>();
            _visibleRows = Array.Empty<LibraryGameRow>();
            _visibleInstalledRows = Array.Empty<LibraryGameRow>();
            _visibleAvailableRows = Array.Empty<LibraryGameRow>();
            _visibleSuggestedRows = Array.Empty<LibraryGameRow>();
            _visibleOtherAvailableRows = Array.Empty<LibraryGameRow>();
            _libraryDiscoverMatches = Array.Empty<LibraryGameRow>();
            return;
        }
        var projection = LibraryProjection.Project(
            _data.Games,
            _data.Modules,
            _data.Offers,
            _activeTriggers);
        // Publish the entire new projection atomically. Visually identical cards may
        // carry a different launch identity or offer; never reuse them based on labels.
        _allEntries = projection.Entries;
        _allRows = projection.AllRows;
        _installedRows = projection.InstalledRows;
        _availableRows = projection.AvailableRows;
        ApplySearchLocked();
        ResolveSelectionLocked();
    }

    private void ApplySearchLocked()
    {
        var previousVisibleRows = _visibleRows;
        var previousVisibleInstalled = _visibleInstalledRows;
        var previousVisibleAvailable = _visibleAvailableRows;
        var previousSuggested = _visibleSuggestedRows;
        var previousOtherAvailable = _visibleOtherAvailableRows;
        var previousDiscoverMatches = _libraryDiscoverMatches;
        var globalTerms = LibraryProjection.ParseSearchTerms(_searchText);
        var libraryTerms = LibraryProjection.ParseSearchTerms(_librarySearchText);
        var discoverTerms = LibraryProjection.ParseSearchTerms(_discoverSearchText);
        if (globalTerms.Count == 0 && libraryTerms.Count == 0 && discoverTerms.Count == 0)
        {
            _visibleRows = StableList(previousVisibleRows, _allRows);
            _visibleInstalledRows = StableList(previousVisibleInstalled, _installedRows);
            _visibleAvailableRows = StableList(previousVisibleAvailable, _availableRows);
        }
        else
        {
            var installed = new List<LibraryGameRow>();
            var available = new List<LibraryGameRow>();
            foreach (var entry in _allEntries)
            {
                if (entry.Row.Section == LibraryGameSection.Installed)
                {
                    if (MatchesAll(entry, globalTerms, libraryTerms))
                        installed.Add(entry.Row);
                }
                else if (MatchesAll(entry, globalTerms, discoverTerms))
                {
                    available.Add(entry.Row);
                }
            }
            _visibleInstalledRows = StableList(previousVisibleInstalled, installed.ToArray());
            _visibleAvailableRows = StableList(previousVisibleAvailable, available.ToArray());
            var visible = new LibraryGameRow[installed.Count + available.Count];
            for (var index = 0; index < installed.Count; index++)
                visible[index] = installed[index];
            for (var index = 0; index < available.Count; index++)
                visible[installed.Count + index] = available[index];
            _visibleRows = StableList(previousVisibleRows, visible);
        }

        var libraryHasQuery = globalTerms.Count > 0 || libraryTerms.Count > 0;
        if (libraryHasQuery)
        {
            var matches = new List<LibraryGameRow>(
                Math.Min(MaximumLibraryDiscoverMatches, _availableRows.Count));
            foreach (var entry in _allEntries)
            {
                if (entry.Row.Section != LibraryGameSection.Available)
                    continue;
                if (!MatchesAll(entry, globalTerms, libraryTerms))
                    continue;
                matches.Add(entry.Row);
                if (matches.Count >= MaximumLibraryDiscoverMatches)
                    break;
            }
            _libraryDiscoverMatches = StableList(previousDiscoverMatches, matches.ToArray());
        }
        else
        {
            _libraryDiscoverMatches = StableList(
                previousDiscoverMatches,
                Array.Empty<LibraryGameRow>());
        }

        var suggested = new List<LibraryGameRow>();
        var other = new List<LibraryGameRow>();
        foreach (var row in _visibleAvailableRows)
        {
            if (row.Suggested)
                suggested.Add(row);
            else
                other.Add(row);
        }
        _visibleSuggestedRows = StableList(previousSuggested, suggested.ToArray());
        _visibleOtherAvailableRows = StableList(previousOtherAvailable, other.ToArray());
    }

    private static IReadOnlyList<T> StableList<T>(IReadOnlyList<T> previous, IReadOnlyList<T> next)
        where T : class
        => SameReferences(previous, next) ? previous : next;

    private static bool SameReferences<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
        where T : class
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            if (!ReferenceEquals(left[index], right[index]))
                return false;
        }
        return true;
    }

    private static bool MatchesAll(
        LibraryIndexedRow entry,
        IReadOnlyList<string> globalTerms,
        IReadOnlyList<string> scopedTerms) =>
        (globalTerms.Count == 0 || LibraryProjection.Matches(entry, globalTerms))
        && (scopedTerms.Count == 0 || LibraryProjection.Matches(entry, scopedTerms));

    private void ResolveSelectionLocked()
    {
        if (_selectedKey is null)
            return;
        var resolved = FindRowByKeyLocked(_selectedKey);
        if (resolved is not null)
        {
            _selectedKey = resolved.Key;
            return;
        }
        if (_hasLoaded && !_isLoading)
            _selectedKey = null;
    }

    private LibraryGameRow? FindRowByKeyLocked(string key)
    {
        foreach (var row in _allRows)
        {
            if (string.Equals(row.Key, key, StringComparison.Ordinal))
                return row;
        }
        if (key.StartsWith(LibraryProjection.OfferKeyPrefix, StringComparison.Ordinal))
        {
            var offerId = key[LibraryProjection.OfferKeyPrefix.Length..];
            if (offerId.Length == 0)
                return null;
            foreach (var row in _allRows)
            {
                if (row.OfferId is { } candidate
                    && GameIdAliases.Matches(candidate, offerId))
                {
                    return row;
                }
            }
            return null;
        }
        if (key.StartsWith(LibraryProjection.GameKeyPrefix, StringComparison.Ordinal))
        {
            var gameId = key[LibraryProjection.GameKeyPrefix.Length..];
            if (gameId.Length == 0)
                return null;
            foreach (var row in _allRows)
            {
                var knownGameId = row.Game?.GameId ?? row.GameId;
                if (knownGameId is not null && GameIdAliases.Matches(knownGameId, gameId))
                    return row;
            }
        }
        return null;
    }

    private void SetSelectionKey(string? key)
    {
        var changed = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var next = key;
            if (key is not null && FindRowByKeyLocked(key) is { } resolved)
                next = resolved.Key;
            changed = !string.Equals(_selectedKey, next, StringComparison.Ordinal);
            if (changed)
                _selectedKey = next;
        }
        if (changed)
            RaiseChanged();
    }

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        if (!_descriptor.Matches(change))
            return;
        bool epochChanged;
        lock (_gate)
        {
            epochChanged = _stamp is { } committed
                && !string.IsNullOrEmpty(change.DaemonEpoch)
                && !string.Equals(committed.DaemonEpoch, change.DaemonEpoch, StringComparison.Ordinal);
        }
        InvalidateFromState(
            dedupeReset: false,
            identityChanged: epochChanged,
            clearSurfaces: epochChanged);
    }

    private void OnCatalogChanged(CatalogChangedEvent catalog)
    {
        bool identityChanged;
        bool epochChanged;
        lock (_gate)
        {
            if (_stamp is { } committed)
            {
                epochChanged = !string.IsNullOrEmpty(catalog.DaemonEpoch)
                    && !string.Equals(committed.DaemonEpoch, catalog.DaemonEpoch, StringComparison.Ordinal);
                var generationChanged = !string.IsNullOrEmpty(catalog.CatalogGeneration)
                    && !string.Equals(
                        committed.CatalogGeneration,
                        catalog.CatalogGeneration,
                        StringComparison.Ordinal);
                identityChanged = epochChanged || generationChanged;
            }
            else
            {
                identityChanged = false;
                epochChanged = false;
            }
        }
        InvalidateFromState(
            dedupeReset: true,
            identityChanged: identityChanged,
            clearSurfaces: epochChanged);
    }

    private void OnResyncRequired(ResyncRequiredEvent resync)
    {
        bool identityChanged;
        bool epochChanged;
        lock (_gate)
        {
            if (_stamp is { } committed)
            {
                epochChanged = resync.Reason == StateResyncReasons.EpochChanged
                    || (!string.IsNullOrEmpty(resync.DaemonEpoch)
                        && !string.Equals(
                            committed.DaemonEpoch,
                            resync.DaemonEpoch,
                            StringComparison.Ordinal));
                var generationChanged = resync.Reason == StateResyncReasons.CatalogChanged
                    || (!string.IsNullOrEmpty(resync.CatalogGeneration)
                        && !string.Equals(
                            committed.CatalogGeneration,
                            resync.CatalogGeneration,
                            StringComparison.Ordinal));
                identityChanged = epochChanged || generationChanged;
            }
            else
            {
                identityChanged = false;
                epochChanged = false;
            }
        }
        InvalidateFromState(
            dedupeReset: true,
            identityChanged: identityChanged,
            clearSurfaces: epochChanged);
    }

    private void OnStampChanged(StateStamp stamp)
    {
        bool resetChanged;
        bool epochMismatch;
        bool identityMismatch;
        lock (_gate)
        {
            if (_disposed)
                return;
            resetChanged = _state is not null && _state.ResetVersion != _lastResetVersion;
            if (_stamp is { } committed)
            {
                epochMismatch = !string.Equals(
                    committed.DaemonEpoch,
                    stamp.DaemonEpoch,
                    StringComparison.Ordinal);
                identityMismatch = !committed.SameEpoch(stamp);
            }
            else
            {
                epochMismatch = false;
                identityMismatch = false;
            }
        }
        if (resetChanged)
        {
            InvalidateFromState(
                dedupeReset: true,
                identityChanged: identityMismatch,
                clearSurfaces: epochMismatch);
        }
        else if (identityMismatch)
        {
            InvalidateFromState(
                dedupeReset: false,
                identityChanged: true,
                clearSurfaces: epochMismatch);
        }
    }

    private void OnStateStatusChanged(StateWatchStatus status)
    {
        if (status == StateWatchStatus.Connected)
        {
            bool recover;
            lock (_gate)
                recover = !_disposed && _recoveryPending && !_hasLoaded;
            if (recover)
                InvalidateFromState(
                    dedupeReset: false,
                    identityChanged: false,
                    clearSurfaces: false);
            return;
        }
        if (status is not (StateWatchStatus.Faulted or StateWatchStatus.Stopped))
            return;
        CancellationTokenSource? cts = null;
        var changed = false;
        var surfacesCleared = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (!_hasLoaded
                && _data is null
                && _stamp is null
                && _loadCompletion is null
                && !_isLoading
                && _loadCts is null
                && _error is null
                && _registryError is null
                && _surfaces.Count == 0)
            {
                return;
            }
            _generation++;
            cts = _loadCts;
            _isLoading = false;
            _error = null;
            _registryError = null;
            _loadCts = null;
            _loadCompletion = null;
            _activeLoad = Task.CompletedTask;
            surfacesCleared = ClearSnapshotLocked(clearSurfaces: true);
            _recoveryPending = true;
            changed = true;
        }
        CancelCts(cts);
        if (changed)
        {
            if (surfacesCleared)
                OnPropertyChanged(nameof(Surfaces));
            RaiseChanged();
        }
    }

    private bool ClearSnapshotLocked(bool clearSurfaces)
    {
        _data = null;
        _stamp = null;
        _observedAt = null;
        _apiDiagnostics = [];
        _diagnostics = [];
        _allEntries = [];
        _allRows = [];
        _installedRows = [];
        _availableRows = [];
        _visibleRows = [];
        _visibleInstalledRows = [];
        _visibleAvailableRows = [];
        _visibleSuggestedRows = [];
        _visibleOtherAvailableRows = [];
        _libraryDiscoverMatches = [];
        _hasLoaded = false;
        _activeTriggers.Clear();
        _triggerVersion++;
        if (!clearSurfaces)
            return false;
        _surfaces = [];
        _surfaceVersion++;
        return true;
    }

    private void InvalidateFromState(
        bool dedupeReset,
        bool identityChanged,
        bool clearSurfaces)
    {
        PendingLoad? reload = null;
        CancellationTokenSource? previousLoad = null;
        var changed = false;
        var surfacesChanged = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (_state is not null)
            {
                var resetVersion = _state.ResetVersion;
                if (dedupeReset && _lastResetVersion == resetVersion)
                    return;
                _lastResetVersion = resetVersion;
            }
            if (_hasLoaded
                || _data is not null
                || _stamp is not null
                || _loadCompletion is { Task.IsCompleted: false }
                || _isLoading
                || _loadCts is not null)
            {
                previousLoad = _loadCts;
                if (identityChanged)
                    surfacesChanged = ClearSnapshotLocked(clearSurfaces);
                _isLoading = false;
                _error = null;
                _registryError = null;
                _loadCts = null;
                _loadCompletion = null;
                _activeLoad = Task.CompletedTask;
                changed = true;
                reload = PrepareLoadLocked(
                    force: true,
                    refreshRegistry: false,
                    CancellationToken.None);
            }
            else if (_error is not null || _registryError is not null || _recoveryPending)
            {
                _error = null;
                _registryError = null;
                changed = true;
                reload = PrepareLoadLocked(
                    force: true,
                    refreshRegistry: false,
                    CancellationToken.None);
            }
        }
        // PrepareLoadLocked already advanced the generation, so an inlined cancellation
        // continuation cannot finalize the superseded load as current.
        CancelCts(previousLoad);
        if (reload is { } pending)
        {
            if (surfacesChanged)
                OnPropertyChanged(nameof(Surfaces));
            Launch(pending);
        }
        else if (changed)
        {
            RaiseChanged();
        }
    }

    private bool TryReadActiveTriggers(out HashSet<string> triggers)
    {
        triggers = new HashSet<string>(StringComparer.Ordinal);
        if (_triggerSource is null)
            return true;
        try
        {
            var snapshot = _triggerSource.GetActiveTriggers();
            if (snapshot is null)
                return true;
            foreach (var trigger in snapshot)
            {
                if (!string.IsNullOrWhiteSpace(trigger))
                    triggers.Add(trigger);
            }
            return true;
        }
        catch (Exception)
        {
            triggers = new HashSet<string>(StringComparer.Ordinal);
            return false;
        }
    }

    private static bool IsGameOffer(ModuleOffer offer) =>
        string.Equals(offer.Kind, GameKind, StringComparison.OrdinalIgnoreCase);

    private static bool IsRestartableCursor(ApiException exception, string? cursor) =>
        exception.Error.Code == ApiErrorCodes.StaleCursor
        || (cursor is not null && exception.Error.Code == ApiErrorCodes.InvalidCursor);

    private static ApiException MalformedCursor(string surface, string reason, int pages) =>
        new(new ApiError(
            ApiErrorCodes.InvalidCursor,
            $"The {surface} query returned a malformed page cursor ({reason}); pagination stopped after {pages.ToString(CultureInfo.InvariantCulture)} page(s).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["surface"] = surface,
                ["reason"] = reason,
                ["pages"] = pages.ToString(CultureInfo.InvariantCulture),
            }));

    private static ApiException StaleStamp(string message) =>
        new(new ApiError(ApiErrorCodes.StaleCursor, message));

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

    private static IReadOnlyList<ModuleSurface>? ReplaceSurface(
        IReadOnlyList<ModuleSurface> surfaces,
        ModuleSurface updated)
    {
        for (var index = 0; index < surfaces.Count; index++)
        {
            if (!string.Equals(surfaces[index].Id, updated.Id, StringComparison.Ordinal))
                continue;
            var copy = surfaces.ToArray();
            copy[index] = updated;
            return copy;
        }
        return null;
    }

    private sealed record LibraryData(
        IReadOnlyList<GameCard> Games,
        IReadOnlyList<ModuleInfo> Modules,
        IReadOnlyList<ModuleOffer> Offers,
        IReadOnlyList<ApiDiagnostic> Diagnostics,
        DateTimeOffset ObservedAt,
        StateStamp Stamp,
        LibraryRegistryMetadata? Registry,
        IReadOnlyList<ModuleSurface> Surfaces,
        ModuleCatalog? Catalog);

    private sealed record LibraryRegistryMetadata(
        string Source,
        string Name,
        DateTimeOffset IssuedAt,
        DateTimeOffset ExpiresAt,
        bool Stale,
        string? Warning,
        IReadOnlyList<ModuleRegistrySourceInfo> Sources,
        int HiddenForPlatform,
        IReadOnlyList<ModuleOffer> Stores,
        IReadOnlyList<ModuleOffer> Providers);

    private sealed record LibraryLoadResult(
        LibraryData Data,
        IReadOnlySet<string>? ActiveTriggers,
        PresentedError? RegistryError);

    private sealed record RegistryLoad(
        IReadOnlyList<ModuleOffer> Offers,
        StateStamp? Stamp,
        LibraryRegistryMetadata? Metadata,
        PresentedError? RegistryError);

    private sealed record ModulesLoad(
        IReadOnlyList<ModuleInfo> Modules,
        StateStamp Stamp);

    private enum CommitOutcome
    {
        Committed,
        StaleReset,
        Superseded,
    }

    private enum LoadCompletion
    {
        Current,
        Superseded,
        Disposed,
    }

    private readonly record struct PendingLoad(
        long Generation,
        CancellationTokenSource Cts,
        TaskCompletionSource Completion,
        bool RefreshRegistry,
        long ResetVersion,
        StateStamp? StartStamp,
        long TriggerVersion,
        long SurfaceVersion,
        LibraryData? Previous = null);
}
