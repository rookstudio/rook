using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One installed module row with selection forwarding.</summary>
public sealed class ModuleInstalledItemViewModel
{
    /// <summary>Creates an installed module projection.</summary>
    public ModuleInstalledItemViewModel(
        ModuleInfo module,
        bool selected,
        Action<string> selectModule)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(selectModule);
        Id = module.Id;
        Version = module.Version;
        Kind = module.Kind;
        Origin = module.Origin;
        Signed = module.Signed;
        Verification = module.Verification;
        HealthState = module.Health?.State ?? string.Empty;
        HealthErrors = string.Join("; ", module.Health?.Errors ?? []);
        IsSelected = selected;
        SelectCommand = new RelayCommand(() => selectModule(Id));
    }

    /// <summary>Module id.</summary>
    public string Id { get; }

    /// <summary>Module version.</summary>
    public string Version { get; }

    /// <summary>Module kind.</summary>
    public string Kind { get; }

    /// <summary>Module origin.</summary>
    public string Origin { get; }

    /// <summary>Whether the module has a signature.</summary>
    public bool Signed { get; }

    /// <summary>Verification state.</summary>
    public string Verification { get; }

    /// <summary>Observed health state.</summary>
    public string HealthState { get; }

    /// <summary>Observed health errors text.</summary>
    public string HealthErrors { get; }

    /// <summary>Whether this row is selected.</summary>
    public bool IsSelected { get; }

    /// <summary>Selects this module for read-only detail.</summary>
    public ICommand SelectCommand { get; }
}

/// <summary>One registry offer row.</summary>
public sealed class ModuleRegistryOfferViewModel
{
    /// <summary>Creates an offer projection.</summary>
    public ModuleRegistryOfferViewModel(ModuleOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        Id = offer.Id;
        Version = offer.Version;
        DisplayName = offer.DisplayName;
        Summary = offer.Summary;
        Installed = offer.Installed;
        InstalledVersion = offer.InstalledVersion ?? string.Empty;
        UpdateAvailable = offer.UpdateAvailable;
    }

    /// <summary>Offer id.</summary>
    public string Id { get; }

    /// <summary>Offer version.</summary>
    public string Version { get; }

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
}

/// <summary>UI-thread adapter for the read-only modules surface. It exposes no mutation commands:
/// the typed module API has no install, update, remove or rollback operation.</summary>
public sealed class ModulesScreenViewModel : ObservableObject
{
    private readonly ModulesViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<ModuleInstalledItemViewModel> _installed = [];
    private IReadOnlyList<ModuleRegistryOfferViewModel> _registryOffers = [];
    private IReadOnlyList<string> _warnings = [];
    private IReadOnlyList<string> _duplicateIds = [];
    private IReadOnlyList<string> _bundledRoots = [];
    private IReadOnlyList<string> _selectedWarnings = [];
    private ErrorViewModel? _installedError;
    private ErrorViewModel? _registryError;
    private ErrorViewModel? _detailError;
    private bool _isInstalledTab;
    private bool _isRegistryTab;
    private bool _hasLoadedInstalled;
    private bool _isLoadingInstalled;
    private bool _isLoadingMoreInstalled;
    private bool _isInstalledEmpty;
    private bool _installedHasMore;
    private bool _hasLoadedRegistry;
    private bool _isLoadingRegistry;
    private bool _isLoadingMoreRegistry;
    private bool _isRegistryEmpty;
    private bool _registryHasMore;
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

    /// <summary>Creates the modules screen adapter.</summary>
    public ModulesScreenViewModel(
        ModulesViewModel core,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        ShowInstalledTabCommand = new AsyncRelayCommand(() => SelectTabAsync(ModulesTab.Installed));
        ShowRegistryTabCommand = new AsyncRelayCommand(() => SelectTabAsync(ModulesTab.Registry));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadMoreInstalledCommand = new AsyncRelayCommand(LoadMoreInstalledAsync);
        LoadMoreRegistryCommand = new AsyncRelayCommand(LoadMoreRegistryAsync);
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

    /// <summary>Always false: module mutations are unavailable in this read-only surface.</summary>
    public bool CanMutate => false;

    /// <summary>Read-only notice derived from the Core typed refusal.</summary>
    public string ReadOnlyNotice
    {
        get => _readOnlyNotice;
        private set => SetProperty(ref _readOnlyNotice, value);
    }

    /// <summary>Installed modules.</summary>
    public IReadOnlyList<ModuleInstalledItemViewModel> InstalledModules
    {
        get => _installed;
        private set => SetProperty(ref _installed, value);
    }

    /// <summary>Registry offers.</summary>
    public IReadOnlyList<ModuleRegistryOfferViewModel> RegistryOffers
    {
        get => _registryOffers;
        private set => SetProperty(ref _registryOffers, value);
    }

    /// <summary>Installed inventory warnings.</summary>
    public IReadOnlyList<string> Warnings
    {
        get => _warnings;
        private set => SetProperty(ref _warnings, value);
    }

    /// <summary>Duplicate module ids.</summary>
    public IReadOnlyList<string> DuplicateIds
    {
        get => _duplicateIds;
        private set => SetProperty(ref _duplicateIds, value);
    }

    /// <summary>Bundled module roots.</summary>
    public IReadOnlyList<string> BundledRoots
    {
        get => _bundledRoots;
        private set => SetProperty(ref _bundledRoots, value);
    }

    /// <summary>Selected module warnings.</summary>
    public IReadOnlyList<string> SelectedWarnings
    {
        get => _selectedWarnings;
        private set => SetProperty(ref _selectedWarnings, value);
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
        private set => SetProperty(ref _auditErrors, value);
    }

    /// <summary>Audit notes text.</summary>
    public string AuditNotes
    {
        get => _auditNotes;
        private set => SetProperty(ref _auditNotes, value);
    }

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
        private set => SetProperty(ref _registryWarning, value);
    }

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

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        IsInstalledTab = _core.ActiveTab == ModulesTab.Installed;
        IsRegistryTab = _core.ActiveTab == ModulesTab.Registry;
        ReadOnlyNotice = $"{_core.MutationUnavailable.Code}: {_core.MutationUnavailable.Message}";
        InstalledModules = _core.InstalledModules
            .Select(module => new ModuleInstalledItemViewModel(
                module,
                string.Equals(module.Id, _core.SelectedModuleId, StringComparison.Ordinal),
                SelectModule))
            .ToArray();
        RegistryOffers = _core.RegistryOffers
            .Select(offer => new ModuleRegistryOfferViewModel(offer))
            .ToArray();
        Warnings = _core.Warnings;
        DuplicateIds = _core.DuplicateIds;
        BundledRoots = _core.BundledRoots;
        SelectedWarnings = _core.SelectedModuleWarnings;
        InstalledError = _errorFactory(_core.InstalledError);
        RegistryError = _errorFactory(_core.RegistryError);
        DetailError = _errorFactory(_core.DetailError);
        HasLoadedInstalled = _core.HasLoadedInstalled;
        IsLoadingInstalled = _core.IsLoadingInstalled;
        IsLoadingMoreInstalled = _core.IsLoadingMoreInstalled;
        IsInstalledEmpty = _core.IsInstalledEmpty;
        InstalledHasMore = _core.InstalledHasMore;
        HasLoadedRegistry = _core.HasLoadedRegistry;
        IsLoadingRegistry = _core.IsLoadingRegistry;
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
        RegistryName = _core.RegistryName ?? string.Empty;
        RegistrySource = _core.RegistrySource ?? string.Empty;
        RegistryIssuedAt = Presentation.Timestamp(_core.RegistryIssuedAt);
        RegistryExpiresAt = Presentation.Timestamp(_core.RegistryExpiresAt);
        RegistryStale = _core.RegistryStale;
        RegistryWarning = _core.RegistryWarning ?? string.Empty;
        RegistryHiddenForPlatform = _core.RegistryHiddenForPlatform.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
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
        OnAllPropertiesChanged();
    }

    private void SelectModule(string moduleId) => _ = SelectModuleAsync(moduleId);
}
